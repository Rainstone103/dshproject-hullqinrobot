using System.Text.Json;
using RailwayTour.Core.Ai;
using RailwayTour.Core.Automation;
using RailwayTour.Core.Models;
using RailwayTour.Core.Replay;
using RailwayTour.Core.Settings;

namespace RailwayTour.Core.Engine;

public sealed class BotOptions
{
    public required string RoomId { get; init; }
    public required ApiEndpoint Model { get; init; }
    public required string Nickname { get; init; }
    public required int Seat { get; init; }
    public int ActionDelayMs { get; init; } = 900;
    public int PollIntervalMs { get; init; } = 1200;
    public bool CaptureSnapshots { get; init; } = true;
    public string ReplayDirectory { get; init; } = string.Empty;
    public string ActorKind { get; init; } = "AI";
    /// <summary>期望的牌组名（房主开局时可选），空则不改。</summary>
    public string? DeckName { get; init; }
    /// <summary>期望人数（房主开局时用），0 表示按已坐人数。</summary>
    public int ExpectedPlayers { get; init; }
}

/// <summary>
/// 一个座位上的「自动驾驶」：读页面 → 问模型 → 执行动作 → 记录回放。
/// 与 WebView2 解耦，通过委托注入浏览器能力，方便单测。
/// </summary>
public sealed class GameBot : IGameBot
{
    private readonly Func<string, CancellationToken, Task<string?>> _exec;
    private readonly Func<CancellationToken, Task<byte[]?>> _capture;
    private readonly Func<string, Task> _log;
    private readonly AiClient _ai;
    private readonly Action<Usage.UsageRecord>? _onUsage;

    /// <summary>
    /// 最近修路失败的路线 id。失败通常说明车卡不够或那条路已被占，
    /// 记下来避免本地算法反复选同一条（会死循环）。
    /// </summary>
    private readonly HashSet<int> _failedRoutes = new();

    /// <summary>
    /// 付款时要保底留下的颜色（颜色 → 想留的张数）。
    ///
    /// 「推荐支付」只保证合法不保证划算：用户要攒 6 张蓝修长路，
    /// 它可能吃掉 2 张蓝。这里记录「别动哪些颜色」，
    /// 由 PaymentPlanner 在合法前提下优先花富余颜色。
    /// </summary>
    private readonly Dictionary<TrainColor, int> _paymentReserve = new();
    private readonly List<ChatTurn> _history = new();

    /// <summary>
    /// 我自己修过的路（routeId → 路线描述）。
    ///
    /// 页面探测拿不到「这条路是谁修的」，所以自己记账。
    /// 这个信息必须告诉模型：否则它不知道进度，会重复规划
    /// 或者以为某段还没修。
    /// </summary>
    private readonly Dictionary<int, string> _myRoutes = new();

    /// <summary>车票计划是否已经写进笔记（开局规划一次，之后照做）。</summary>
    private bool _planWritten;

    /// <summary>
    /// 这个 AI 独立的上下文与临时笔记。
    ///
    /// 每个 Bot 实例一份，互不干扰；纯内存、不落盘，
    /// 对局结束或关闭应用时随之消失（用户要求）。
    /// 上下文用到 80% 时自动压缩：早期对话折叠进笔记，只留最近几轮。
    /// </summary>
    private AiMemory? _memory;

    private int _stepIndex;

    public GameBot(
        BotOptions options,
        Func<string, CancellationToken, Task<string?>> exec,
        Func<CancellationToken, Task<byte[]?>> capture,
        Func<string, Task> log,
        Usage.UsageLedger? ledger = null,
        Action<Usage.UsageRecord>? onUsage = null)
    {
        Options = options;
        _exec = exec;
        _capture = capture;
        _log = log;
        _ai = new AiClient(ledger) { OnUsage = onUsage };
        _onUsage = onUsage;
    }

    public BotOptions Options { get; }
    public ReplaySession Replay { get; } = new();
    public GameSnapshot? LastSnapshot { get; private set; }
    public bool IsBusy { get; private set; }
    public bool Stopped { get; private set; }

    public string Nickname => Options.Nickname;

    /// <summary>把铁路快照投影成与游戏无关的状态摘要。</summary>
    public BotStatus? LastStatus => LastSnapshot == null ? null : new BotStatus
    {
        MySeat = LastSnapshot.MySeatNumber,
        PhaseText = LastSnapshot.Phase switch
        {
            GamePhase.Waiting => "等待室",
            GamePhase.TicketChoice => "选车票",
            GamePhase.Playing => LastSnapshot.IsMyTurn ? "我的回合" : "等待对手",
            GamePhase.Finished => "已结束",
            _ => "运行中"
        },
        IsMyTurn = LastSnapshot.IsMyTurn,
        Score = LastSnapshot.MyScore,
        OccupiedSeats = LastSnapshot.Seats.Count(s => s.Occupied),
        IsOwner = LastSnapshot.Seats.Any(s => s.IsMe && s.IsOwner),
        Finished = LastSnapshot.Phase == GamePhase.Finished
    };

    public void Stop() => Stopped = true;

    /// <summary>执行一轮：读页面，需要我出手就出手。返回是否做了动作。</summary>
    public async Task<bool> TickAsync(CancellationToken ct)
    {
        if (Stopped || IsBusy) return false;
        IsBusy = true;
        try
        {
            var probe = await ProbeAsync(ct);
            if (probe == null) return false;

            // 座位信息有时序问题：页面刚加载/刚坐下时座位卡还没渲染，
            // 探测会拿到 MySeat=0、IsOwner=false，于是「应用配置」以为
            // 这个窗口不是房主而跳过（用户截图：页面明明显示房主 AI）。
            // 这里补一次重试，座位卡出现后就能读到。
            if (probe.MySeat <= 0 && probe.Phase != "Home")
            {
                await Task.Delay(400, ct);
                var again = await ProbeAsync(ct);
                if (again != null && again.MySeat > 0) probe = again;
            }

            var snap = probe.ToSnapshot();
            snap.RoomId = Options.RoomId;
            LastSnapshot = snap;

            if (_lastPhase != probe.Phase || probe.AvailableActions.Count > 0)
            {
                _lastPhase = probe.Phase;
                await _log($"  [{Options.Nickname}] 阶段={probe.Phase} 我=#{probe.MySeat} 房主={probe.IsOwner} " +
                           $"可坐={probe.JoinableSeats.Count} 可确认票={probe.CanConfirmTickets} " +
                           $"轮到={probe.IsMyTurn} 动作=[{string.Join(",", probe.AvailableActions)}]");
            }

            if (probe.Phase == "Waiting")
            {
                await HandleWaitingAsync(probe, ct);
                return false;
            }

            // 还没坐上座时，不管页面判成什么阶段，先想办法坐下
            if (probe.MySeat == 0 && probe.JoinableSeats.Count > 0)
            {
                await HandleWaitingAsync(probe, ct);
                return false;
            }

            if (probe.Phase == "TicketChoice")
            {
                // 票还没渲染出来（显示「等待其他玩家选起始车票」）→ 这一轮先不做
                if (probe.OfferedTickets.Count == 0)
                {
                    var note = $"wait|my={probe.MyTickets.Count}|keep={probe.TicketPickerOpen}|turn={probe.TurnText}";
                    if (_lastTicketNote != note)
                    {
                        _lastTicketNote = note;
                        await _log($"  [{Options.Nickname}] 选票阶段诊断: 候选 0 张，" +
                                   $"我的票 {probe.MyTickets.Count} 张，选票面板={probe.TicketPickerOpen}，" +
                                   $"回合文字「{probe.TurnText}」");
                    }
                    return false;
                }

                if (_lastTicketNote != $"{probe.OfferedTickets.Count}/{probe.SelectedTicketCount}")
                {
                    _lastTicketNote = $"{probe.OfferedTickets.Count}/{probe.SelectedTicketCount}";
                    await _log($"  [{Options.Nickname}] 选票: 候选 {probe.OfferedTickets.Count} 张，" +
                               $"已选 {probe.SelectedTicketCount} 张，可确认={probe.CanConfirmTickets}");
                }

                // 选票要两步：先点票（≥2 张），确认按钮才会启用
                if (!probe.CanConfirmTickets)
                {
                    if (probe.OfferedTickets.Count < 2) return false;
                    if (_ticketClicks >= 4) return false;   // 防止死循环

                    var need = Math.Max(2, probe.SelectedTicketCount + 1);
                    var clickResult = await _exec(ActionScripts.SelectTopTickets(need), ct);
                    _ticketClicks++;
                    await _log($"  [{Options.Nickname}] 点选车票（选 {need} 张）: {ResultText(clickResult)}");
                    await Task.Delay(Options.ActionDelayMs, ct);
                    return true;
                }

                _ticketClicks = 0;
                _lastTicketNote = null;
                return await ChooseTicketsAsync(snap, probe, ct);
            }

            if (probe.Phase == "Playing")
            {
                if (!probe.IsMyTurn) return false;
                if (probe.AvailableActions.Count == 0) return false;
                return await PlayTurnAsync(snap, probe, ct);
            }

            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            await _log($"  [{Options.Nickname}] 轮询异常: {ex.GetBaseException().Message}");
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 分步修路：唤出选中态 → 循环导航到目标路线 → 点修建。
    /// 每一步之间都要等页面重新渲染，否则 aria-pressed 不会更新，
    /// 连点会把选中态甩到随机一条路线上（之前就踩过这个坑）。
    /// </summary>
    private async Task<bool> ClaimRouteAsync(int wantId, string? useColor, GameAction? action, CancellationToken ct)
    {
        const int StepDelay = 130;

        async Task<int?> SelectedAsync()
        {
            var raw = await _exec(ActionScripts.SelectedRouteId(), ct);
            if (string.IsNullOrWhiteSpace(raw)) return null;
            try
            {
                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;
                if (!root.TryGetProperty("ok", out var ok) || !ok.GetBoolean()) return null;
                if (!root.TryGetProperty("id", out var id)) return null;
                return id.ValueKind == JsonValueKind.Null ? null : id.GetInt32();
            }
            catch (JsonException)
            {
                return null;
            }
        }

        // 1) 唤出选中态
        var cur = await SelectedAsync();
        if (cur == null)
        {
            await _exec(ActionScripts.CycleRoute(true), ct);
            await Task.Delay(StepDelay, ct);
            cur = await SelectedAsync();
        }

        if (cur == null)
        {
            await _log($"  [{Options.Nickname}] 修路：没有出现候选路线（可能不是我的回合）");
            return false;
        }

        // 2) 导航到目标：候选路线数量有限，绕一圈还没到就说明目标不在候选里
        //    （车卡不够 / 已被别人占 / 颜色不匹配），此时改修当前选中的那条更划算。
        if (wantId > 0 && cur != wantId)
        {
            var seen = new HashSet<int>();
            if (cur != null) seen.Add(cur.Value);

            for (var step = 0; step < 60; step++)
            {
                var raw = await _exec(ActionScripts.CycleRoute(true), ct);
                if (!IsOk(raw)) break;
                await Task.Delay(StepDelay, ct);

                var now = await SelectedAsync();
                if (now == null) break;
                cur = now;

                if (cur == wantId) break;

                // 绕回起点说明候选已经走完一圈
                if (!seen.Add(cur.Value)) break;
            }
        }

        // 导航不到目标 → 放弃本轮，绝不「改修当前选中的那条」。
        //
        // 这里以前是改修当前选中，后果很严重：
        // 目标是规划里的路段（比如洛杉矶—芝加哥主干），但车卡不够或
        // 被对手占了，导航失败后就顺手修了当前选中的另一条——
        // 那条往往不在车票规划上，于是绿色路网分成几段互不相连，
        // 白花车卡还没推进任何一张票（用户截图反馈「ai还是做了额外功」）。
        //
        // 正确做法：修不了就不修，本轮改抽牌攒资源，等够了再修计划内的路。
        if (wantId > 0 && cur != wantId)
        {
            await _log($"  [{Options.Nickname}] 修路：目标 {wantId} 不在候选里（车卡不足/被占），本轮放弃，改攒牌");
            return false;
        }

        // 3) 确认修建
        var result = await _exec(ActionScripts.ClaimCurrent(useColor, PayPlanJson(action)), ct);
        var ok = IsOk(result);
        await _log($"  [{Options.Nickname}] 修路 #{cur}: {ResultText(result)}");

        if (!ok)
        {
            // 页面刚轮到我时修建按钮可能还没渲染，稍等重试一次
            await Task.Delay(Math.Max(400, Options.ActionDelayMs / 2), ct);
            result = await _exec(ActionScripts.ClaimCurrent(useColor, PayPlanJson(action)), ct);
            ok = IsOk(result);
            if (ok) await _log($"  [{Options.Nickname}] 修路重试成功: {ResultText(result)}");
        }

        if (!ok)
        {
            // 还有另一种修路界面：选中路线后出现「颜色格 + 推荐支付 + 确认修建」，
            // 没有「XX N 修建」按钮（英国版「任意同色」等）。
            //
            // 这里不用「推荐支付」——它只保证合法，不保证划算：
            // 你要攒 6 张蓝修长路，它可能吃掉 2 张蓝。
            // 改成自己算方案（优先花富余颜色、避开要留的），按方案填格子。
            await Task.Delay(250, ct);

            var payProbe = await ProbeAsync(ct);
            if (payProbe?.HasPaymentPanel == true)
            {
                var length = payProbe.Routes.FirstOrDefault(r => r.Id == cur)?.Length ?? 0;
                var hand = payProbe.ToSnapshot().Hand
                    .Where(h => h.Count > 0)
                    .ToDictionary(h => h.Color, h => h.Count);

                // 优先用 AI 自己定的付款组合：它知道自己在攒什么颜色修长路。
                // 只有它没给、或给的组合不合法（张数不对/牌不够）时，
                // 才退回启发式（优先花富余颜色）。
                PaymentPlanner.Plan? plan = null;
                if (action.PayPlan is { Count: > 0 } wanted)
                {
                    if (wanted.Values.Sum() == length && IsPayPlanFeasible(wanted, hand))
                    {
                        plan = new PaymentPlanner.Plan(
                            new Dictionary<TrainColor, int>(wanted),
                            string.IsNullOrWhiteSpace(action.PayReason) ? "AI 自选组合" : action.PayReason!);
                    }
                    else
                    {
                        await _log($"  [{Options.Nickname}] AI 给的付款组合不可行" +
                                   $"（{string.Join("+", wanted.Select(kv => $"{kv.Key.ToChinese()}{kv.Value}"))}，" +
                                   $"需要 {length} 张），改用自动分配");
                    }
                }

                plan ??= PaymentPlanner.Choose(
                    hand, length, requiredColor: null, reserve: _paymentReserve);

                if (plan != null)
                {
                    var planJson = System.Text.Json.JsonSerializer.Serialize(
                        plan.Use.ToDictionary(kv => kv.Key.ToChinese(), kv => kv.Value));

                    var pay = await _exec(ActionScripts.PayWithPlan(planJson), ct);
                    if (IsOk(pay))
                    {
                        ok = true;
                        await _log($"  [{Options.Nickname}] 修路 #{cur} 付款 {plan.Describe()}" +
                                   $"（{plan.Reason}）: {ResultText(pay)}");
                    }
                    else
                    {
                        await _log($"  [{Options.Nickname}] 按计划付款失败: {ResultText(pay)}，退回推荐支付");
                    }
                }

                if (!ok)
                {
                    // 自己算的方案没成功（页面结构没猜对等），退回游戏推荐
                    var pay = await _exec(ActionScripts.ConfirmPayment(), ct);
                    if (IsOk(pay))
                    {
                        ok = true;
                        await _log($"  [{Options.Nickname}] 修路 #{cur}（推荐支付）: {ResultText(pay)}");
                    }
                }
            }
        }

        if (ok)
        {
            // 修成了：这条不再是失败项
            if (cur != null) _failedRoutes.Remove(cur.Value);
            await Task.Delay(Options.ActionDelayMs, ct);
        }
        else
        {
            // 失败：记下来别再选它，避免死循环
            if (cur != null) _failedRoutes.Add(cur.Value);
            if (wantId > 0) _failedRoutes.Add(wantId);
        }

        return ok;
    }

    /// <summary>
    /// 算出「哪些颜色的车卡要留着，别在付款时花掉」。
    ///
    /// 规则（保守但有效）：
    ///   - 手上超过 4 张的颜色，留 4 张（够修一条长路的量），多的可以花
    ///   - 少于等于 4 张的颜色不设保底：本来就不够修长路，留着也没用，
    ///     不如花掉换分数
    ///   - 火车头永远留（万能牌，关键时刻才用）
    ///
    /// 注意这是启发式，不是最优解：真正的长路规划要看车票和地图。
    /// 但比起「让推荐支付随便花」，这样已经能保住攒的颜色。
    /// </summary>
    private void RefreshPaymentReserve(PageProbe probe, int routeId)
    {
        _paymentReserve.Clear();

        var snap = probe.ToSnapshot();
        foreach (var card in snap.Hand)
        {
            if (card.Color == TrainColor.Unknown || card.Count <= 0) continue;

            if (card.Color == TrainColor.Locomotive)
            {
                // 火车头尽量不动，除非多到用不完
                if (card.Count > 2) _paymentReserve[TrainColor.Locomotive] = card.Count - 1;
                else _paymentReserve[TrainColor.Locomotive] = card.Count;
                continue;
            }

            // 攒到 4 张以上的颜色，留够 4 张（一条 4 节长路的量）
            if (card.Count > 4) _paymentReserve[card.Color] = 4;
        }
    }

    /// <summary>
    /// 把 AI 给的付款组合转成 JS 能直接用的 JSON（颜色名用中文，和按钮文案一致）。
    /// 没给就返回 null，脚本会退回启发式。
    /// </summary>
    private static string? PayPlanJson(GameAction? action)
    {
        if (action?.PayPlan is not { Count: > 0 } plan) return null;
        var map = plan
            .Where(kv => kv.Value > 0)
            .ToDictionary(kv => kv.Key.ToChinese(), kv => kv.Value);
        return map.Count == 0
            ? null
            : System.Text.Json.JsonSerializer.Serialize(map);
    }

    /// <summary>
    /// 检查 AI 给的付款组合是否真的付得起（每种颜色不超过手牌张数）。
    /// 模型偶尔会编出「蓝 5 张」但手里只有 2 张，必须先验一遍再执行。
    /// </summary>
    private static bool IsPayPlanFeasible(
        IReadOnlyDictionary<TrainColor, int> plan,
        IReadOnlyDictionary<TrainColor, int> hand)
    {
        foreach (var kv in plan)
        {
            if (kv.Value <= 0) return false;
            if (!hand.TryGetValue(kv.Key, out var have) || have < kv.Value) return false;
        }
        return plan.Values.Sum() > 0;
    }

    private async Task<PageProbe?> ProbeAsync(CancellationToken ct)
    {
        string? json;
        try
        {
            // 页面没加载完时 ExecuteScriptAsync 可能长时间挂起，必须限时
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));

            var task = _exec(ProbeScriptRunner.Script, timeout.Token);
            var finished = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(15), ct));
            if (finished != task)
            {
                await _log($"  [{Options.Nickname}] 探测超时（页面可能还在加载）");
                return null;
            }
            json = await task;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await _log($"  [{Options.Nickname}] 探测超时（页面可能还在加载）");
            return null;
        }

        var probe = PageProbe.Parse(json);
        if (probe == null && _lastProbeNote != json)
        {
            _lastProbeNote = json;
            await _log($"  [{Options.Nickname}] 探测失败: {(json == null ? "无返回" : Truncate(json, 200))}");
        }
        return probe;
    }

    private string? _lastProbeNote;
    private string? _lastPhase;

    private async Task HandleWaitingAsync(PageProbe probe, CancellationToken ct)
    {
        // 昵称必须先填好，否则页面不给「加入」入座，也不显示「开始游戏」
        if (!_nicknameSet && probe.NicknameInput && !string.IsNullOrEmpty(Options.Nickname) &&
            !string.Equals(probe.Nickname, Options.Nickname, StringComparison.Ordinal))
        {
            var nickResult = await _exec(ActionScripts.SetNickname(Options.Nickname), ct);
            await _log($"  [{Options.Nickname}] 设置昵称: {ResultText(nickResult)}");
            _nicknameSet = IsOk(nickResult);
            await Task.Delay(Options.ActionDelayMs, ct);
            return;   // 填完昵称后页面会重排，下一轮再坐
        }

        if (probe.MySeat == 0 && probe.JoinableSeats.Count > 0)
        {
            // 坐下可能因为竞态失败（别人同时占座），重试几次
            var result = await _exec(ActionScripts.SitDown(Options.Seat), ct);
            var ok = IsOk(result);
            await _log($"  [{Options.Nickname}] 坐下: {ResultText(result)}");

            await Task.Delay(Options.ActionDelayMs, ct);

            // 复核：真的坐上去了吗
            if (ok)
            {
                var after = await ProbeAsync(ct);
                if (after != null && after.MySeat == 0)
                {
                    _sitAttempts++;
                    if (_sitAttempts <= 3)
                        await _log($"  [{Options.Nickname}] ⚠ 坐下未生效（第 {_sitAttempts} 次），重试");
                }
                else
                {
                    _sitAttempts = 0;
                }
            }
            return;
        }

        // 房主开局：等所有人坐好
        // 注意：非房主也能看到「开始游戏」按钮（只是禁用/无效），必须确认自己真是房主
        if (probe.IsOwner && probe.MySeat > 0 && probe.HasStartButton)
        {
            var occupied = probe.Seats.Count(s => s.Occupied);

            var want = Options.ExpectedPlayers > 0
                ? Options.ExpectedPlayers
                : (probe.StartOptions.TryGetValue("players", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.Number
                    ? p.GetInt32()
                    : occupied);

            if (want > 0 && occupied >= want)
            {
                if (!probe.StartEnabled)
                {
                    // 人数没设对 → 先设配置
                    await _exec(ActionScripts.ConfigureGame(want, Options.DeckName), ct);
                    await Task.Delay(Options.ActionDelayMs, ct);
                    return;
                }

                var result = await _exec(ActionScripts.StartGame(want, Options.DeckName), ct);
                await _log($"  [{Options.Nickname}] 开始游戏({want}人): {ResultText(result)}");
                await Task.Delay(Options.ActionDelayMs * 2, ct);
            }
            else if (want > 0 && occupied < want)
            {
                if (_lastWaitNote != $"{occupied}/{want}")
                {
                    _lastWaitNote = $"{occupied}/{want}";
                    await _log($"  [{Options.Nickname}] 等其他人进房：{occupied}/{want} 人已就位");
                }
            }
        }
    }

    private string? _lastWaitNote;
    private string? _lastTicketNote;
    private int _ticketClicks;
    private int _sitAttempts;
    private bool _nicknameSet;

    private async Task<bool> ChooseTicketsAsync(GameSnapshot snap, PageProbe probe, CancellationToken ct)
    {
        var action = await AskAsync(snap, ct, ticketPhase: true);
        if (action == null) return false;

        List<int> ids;
        if (action.Kind == ActionKind.KeepTickets && action.TicketIds is { Count: >= 2 })
            ids = action.TicketIds;
        else
            ids = probe.OfferedTickets.OrderByDescending(t => t.Points).Take(2).Select(t => t.Id).ToList();

        var script = ActionScripts.KeepTickets(ids);
        var raw = await _exec(script, ct);
        var ok = IsOk(raw);
        await RecordAsync(snap, $"保留车票 [{string.Join(",", ids)}]", action, raw, ok, ct);
        await Task.Delay(Options.ActionDelayMs, ct);
        return true;
    }

    private async Task<bool> PlayTurnAsync(GameSnapshot snap, PageProbe probe, CancellationToken ct)
    {
        var action = await AskAsync(snap, ct, ticketPhase: false);
        if (action == null) return false;

        // 对局阶段收到「选票」类动作 = 模型搞错了，用兜底策略
        if (action.Kind is ActionKind.KeepTickets or ActionKind.Unknown or ActionKind.Wait)
        {
            await _log($"  [{Options.Nickname}] 对局阶段收到无效动作 {action.Kind}，改用兜底策略");
            action = FallbackAction(snap, ticketPhase: false);
        }

        string script;
        switch (action.Kind)
        {
            case ActionKind.TakeFaceUp:
            {
                var color = action.Color?.ToChinese() ?? probe.Market.FirstOrDefault() ?? "蓝";
                script = ActionScripts.TakeFaceUp(color);
                break;
            }
            case ActionKind.TakeBlind:
                script = ActionScripts.TakeBlind();
                break;
            case ActionKind.DrawTickets:
                script = ActionScripts.DrawTickets();
                break;
            case ActionKind.ClaimRoute:
            {
                var routeId = action.RouteId ?? probe.SelectedRouteId ?? 0;
                var useColor = action.UseColor?.ToChinese();
                if (string.IsNullOrEmpty(useColor) && action.Color != null) useColor = action.Color.Value.ToChinese();

                // 修路前先定「哪些颜色要留着修长路」。
                // 不然付款面板会把攒着的颜色花掉，长路计划就废了。
                RefreshPaymentReserve(probe, routeId);

                // 修路必须分步走，每步之间要让 React 重新渲染：
                //   1) 点「下一条可修」唤出选中态
                //   2) 反复点上/下一条可修，直到 aria-pressed 落在目标路线
                //   3) 点「XX 修建」确认
                // 页面不响应「点地图路线」选中（脚本 click 和真实鼠标点击都试过，aria-pressed 不变）。
                if (await ClaimRouteAsync(routeId, useColor, action, ct))
                {
                    // 记账：这条路是我修的。
                    // 页面探测分不出归属，只能自己记，否则模型不知道进度。
                    var r = snap.Routes.FirstOrDefault(x => x.Id == routeId);
                    if (r != null) _myRoutes[routeId] = r.ToString();
                    return true;
                }

                await _log($"  [{Options.Nickname}] 修路未成功，本轮改抽牌");
                script = ActionScripts.TakeBlind();
                break;
            }
            case ActionKind.StartGame:
                script = ActionScripts.StartGame(0, null);
                break;
            default:
                await _log($"  [{Options.Nickname}] 未处理的动作 {action.Kind}，改用兜底策略");
                return await ExecuteFallbackAsync(FallbackAction(snap, ticketPhase: false), snap, probe, ct);
        }

        var raw = await _exec(script, ct);
        var ok = IsOk(raw);

        // 动作后复核：手牌/明牌/牌堆有没有真的变化（欧洲版有些点击会「假成功」）
        await Task.Delay(Options.ActionDelayMs, ct);
        var after = await ProbeAsync(ct);
        if (ok && after != null)
        {
            var handBefore = snap.Hand.Sum(h => h.Count);
            var handAfter = after.ToSnapshot().Hand.Sum(h => h.Count);
            var marketBefore = string.Join(",", probe.Market);
            var marketAfter = string.Join(",", after.Market);
            var changed = handAfter != handBefore || marketBefore != marketAfter;

            if (!changed && action.Kind is ActionKind.TakeFaceUp or ActionKind.TakeBlind)
            {
                ok = false;
                await _log($"  [{Options.Nickname}] ⚠ 动作无效：手牌 {handBefore}→{handAfter}，" +
                           $"明牌 [{marketBefore}]→[{marketAfter}]，该动作没被页面接受");
            }
        }

        await RecordAsync(snap, action.ToString(), action, raw, ok, ct);

        if (!ok)
        {
            await _log($"  [{Options.Nickname}] 动作失败: {ResultText(raw)}");

            // 修路经常第一次失败：页面刚轮到我，修建按钮还没渲染出来。
            // 稍等一下重试一次，成功率明显提高。
            if (action.Kind == ActionKind.ClaimRoute)
            {
                await Task.Delay(Math.Max(400, Options.ActionDelayMs / 2), ct);
                var retry = await _exec(script, ct);
                if (IsOk(retry))
                {
                    await _log($"  [{Options.Nickname}] 修路重试成功: {ResultText(retry)}");
                    await Task.Delay(Options.ActionDelayMs, ct);
                    return true;
                }
                await _log($"  [{Options.Nickname}] 修路重试仍失败: {ResultText(retry)}");
            }

            await _exec(ActionScripts.CancelSelection(), ct);
        }

        await Task.Delay(Options.ActionDelayMs, ct);
        return ok;
    }

    /// <summary>执行兜底动作（保证总有一步能做）。</summary>
    private async Task<bool> ExecuteFallbackAsync(GameAction fb, GameSnapshot snap, PageProbe probe, CancellationToken ct)
    {
        string script;
        switch (fb.Kind)
        {
            case ActionKind.ClaimRoute:
                script = ActionScripts.ClaimRoute(
                    fb.RouteId ?? 0,
                    fb.UseColor?.ToChinese(),
                    probe.Routes.FirstOrDefault(r => r.Id == fb.RouteId)?.RawLabel);
                break;
            case ActionKind.TakeFaceUp:
                script = ActionScripts.TakeFaceUp(fb.Color?.ToChinese() ?? "蓝");
                break;
            case ActionKind.DrawTickets:
                script = ActionScripts.DrawTickets();
                break;
            default:
                script = ActionScripts.TakeBlind();
                break;
        }

        var raw = await _exec(script, ct);
        var ok = IsOk(raw);
        await RecordAsync(snap, "[兜底] " + fb.Kind, fb, raw, ok, ct);
        if (!ok) await _exec(ActionScripts.CancelSelection(), ct);
        await Task.Delay(Options.ActionDelayMs, ct);
        return ok;
    }

    private async Task<GameAction?> AskAsync(GameSnapshot snap, CancellationToken ct, bool ticketPhase)
    {
        // 内置本地算法：完全不联网，直接用启发式决策
        if (LocalBrain.IsLocal(Options.Model))
        {
            var local = LocalBrain.Decide(snap, ticketPhase, _failedRoutes);
            if (local != null)
            {
                await _log($"  [{Options.Nickname}] 本地算法 → {local}");
                return local;
            }
            await _log($"  [{Options.Nickname}] 本地算法没有合法动作，等待");
            return null;
        }

        var userPrompt = PromptBuilder.BuildUserPrompt(snap, _memory?.Turns ?? _history, _memory?.Notes, Options.DeckName, _myRoutes);

        // 诊断：把「模型这次看到的规划」记一行。
        // 排查「模型还在乱修路」时，第一件要确认的就是它到底有没有收到规划。
        if (snap.MyTickets.Count > 0)
        {
            var plan = RoutePlanner.BuildPlan(snap);
            var ids = string.Join(",", plan.Select(p => p.Route.Id));
            await _log($"  [{Options.Nickname}] 📋 规划 {plan.Count} 段 [{(ids.Length == 0 ? "无" : ids)}]" +
                       $" · 我修过 {_myRoutes.Count} 段 · 车票 {string.Join("/", snap.MyTickets.Select(t => t.ToString()))}");
        }

        var reply = await _ai.ChatAsync(Options.Model, PromptBuilder.SystemPrompt, userPrompt, ct);

        if (!reply.Success)
        {
            await _log($"  [{Options.Nickname}] AI 调用失败: {reply.Error} → 本地算法接管");
            return LocalBrain.Decide(snap, ticketPhase) ?? FallbackAction(snap, ticketPhase);
        }

        var action = GameAction.Parse(reply.Content ?? string.Empty);
        if (action == null)
        {
            var fixedJson = await _ai.ForceJsonAsync(Options.Model, reply.Content ?? string.Empty, ct);
            action = GameAction.Parse(fixedJson ?? string.Empty);
        }

        if (action == null)
        {
            await _log($"  [{Options.Nickname}] AI 输出无法解析 → 本地算法接管");
            return LocalBrain.Decide(snap, ticketPhase) ?? FallbackAction(snap, ticketPhase);
        }

        if (string.IsNullOrWhiteSpace(action.Reasoning) && !string.IsNullOrWhiteSpace(reply.Content))
            action.Reasoning = Truncate(reply.Content!, 400);

        // 修路必须落在车票规划里。
        //
        // 只靠提示词约束不可靠：模型看到一堆路线 id 仍会随手挑一个，
        // 于是出现「修洛杉矶→拉斯维加斯」这种和车票不相干的路。
        // 这里做一次硬校验：选了计划外的路就换成计划里最该修的那条。
        action = await EnforceRoutePlanAsync(action, snap);

        return action;
    }

    /// <summary>
    /// 硬校验：修路必须落在「车票规划」上。
    ///
    /// 为什么需要它：提示词里已经写了「只在规划路径上选」，
    /// 但模型看到 claimableRoutes 里有很多 id 时仍会随手挑一个，
    /// 结果就是修了一条和车票毫不相干的路（用户截图反馈过）。
    ///
    /// 处理方式：
    ///   · 模型选的 id 在规划里 → 放行
    ///   · 不在规划里，但规划里有现在付得起的 → 换成规划里那条
    ///   · 规划为空（还没抽票 / 都连通了）→ 放行，让模型自由发挥
    /// </summary>
    private async Task<GameAction> EnforceRoutePlanAsync(GameAction action, GameSnapshot snap)
    {
        if (action.Kind != ActionKind.ClaimRoute || action.RouteId == null)
            return action;

        // 先校验 id 是否真实存在（模型偶尔会编一个不存在的 id）
        var exists = snap.Routes.Any(r => r.Id == action.RouteId.Value);
        if (!exists)
        {
            await _log($"  [{Options.Nickname}] ⚠ 路线 #{action.RouteId} 不存在，改由规划决定");
            action.RouteId = null;
        }

        var occupied = snap.OccupiedRouteIds.ToHashSet();
        var plan = RoutePlanner.BuildPlan(snap)
            .Where(p => !occupied.Contains(p.Route.Id))
            .ToList();

        if (plan.Count == 0)
        {
            // 没有规划：至少保证 id 合法，否则退化成不修
            if (action.RouteId == null)
            {
                var any = snap.Routes.FirstOrDefault(r => !occupied.Contains(r.Id));
                if (any != null) action.RouteId = any.Id;
            }
            return action;
        }

        if (action.RouteId == null)
        {
            var pick = RoutePlanner.PickNextRoute(snap, plan);
            if (pick != null) action.RouteId = pick.Id;
            return action;
        }

        var plannedIds = plan.Select(p => p.Route.Id).ToHashSet();
        if (plannedIds.Contains(action.RouteId.Value)) return action;   // 合规

        // 模型挑了计划外的路 → 换成规划里最该修的那条
        var better = RoutePlanner.PickNextRoute(snap, plan);
        if (better == null) return action;

        var oldId = action.RouteId.Value;
        action.RouteId = better.Id;

        var why = plan.FirstOrDefault(p => p.Route.Id == better.Id);
        var tag = why == null ? "" : $"（服务车票 {why.TicketText}）";
        await _log($"  [{Options.Nickname}] ⚠ 路线 #{oldId} 不在车票规划里，改为 #{better.Id} {better}{tag}");

        return action;
    }

    /// <summary>
    /// 上下文用到 80% 就压缩，给后面几轮腾出空间。
    ///
    /// 只在真到阈值时才动手，平时不产生任何开销。
    /// 压缩不碰笔记——笔记是 AI 自己记重点的地方。
    /// </summary>
    private async Task TryCompactAsync()
    {
        if (_memory == null) return;

        var ratio = _memory.UsageRatio(
            PromptBuilder.SystemPrompt.Length,
            4000);   // 用户 prompt 粗估 4KB

        if (ratio < AiMemory.CompactThreshold) return;

        var r = _memory.Compact();
        if (r.Compacted)
        {
            await _log($"  [{Options.Nickname}] 🗜 上下文用到 {ratio:P0}，{r.Message}" +
                       $"（笔记 {r.NotesBytes / 1024}KB）");
        }
    }

    private static GameAction FallbackAction(GameSnapshot snap, bool ticketPhase)
    {
        if (ticketPhase)
        {
            return new GameAction
            {
                Kind = ActionKind.KeepTickets,
                TicketIds = snap.OfferedTickets.OrderByDescending(t => t.Points).Take(2).Select(t => t.Id).ToList(),
                Reasoning = "兜底：保留分数最高的两张车票"
            };
        }

        var claimable = PromptBuilder.ComputeClaimable(snap);
        if (claimable.Count > 0)
        {
            var best = claimable[0];
            return new GameAction
            {
                Kind = ActionKind.ClaimRoute,
                RouteId = best.Route.Id,
                UseColor = best.PayColor,
                Reasoning = "兜底：优先修建可修的最高分路线"
            };
        }

        if (snap.Market.Count > 0)
        {
            var colored = snap.Market.FirstOrDefault(c => c.IsColored());
            return new GameAction
            {
                Kind = ActionKind.TakeFaceUp,
                Color = colored.IsColored() ? colored : snap.Market[0],
                Reasoning = "兜底：拿一张明牌"
            };
        }

        return new GameAction { Kind = ActionKind.TakeBlind, Reasoning = "兜底：暗抽一张" };
    }

    private async Task RecordAsync(GameSnapshot snap, string actionText, GameAction action, string? rawResult, bool ok, CancellationToken ct)
    {
        var step = new ReplayStep
        {
            Index = ++_stepIndex,
            Timestamp = DateTimeOffset.Now,
            Actor = $"#{snap.MySeatNumber} {Options.Nickname}",
            ActorKind = Options.ActorKind,
            ActionText = actionText,
            ActionJson = action.ToJson(),
            Reasoning = action.Reasoning,
            Result = ResultText(rawResult),
            Success = ok,
            SnapshotSummary = BuildSummary(snap)
        };

        if (Options.CaptureSnapshots && !string.IsNullOrEmpty(Options.ReplayDirectory))
        {
            var png = await _capture(ct);
            if (png is { Length: > 0 })
            {
                Directory.CreateDirectory(Options.ReplayDirectory);
                var file = Path.Combine(Options.ReplayDirectory, $"step-{step.Index:D4}.png");
                await File.WriteAllBytesAsync(file, png, ct);
                step.SnapshotFile = Path.GetFileName(file);
            }
        }

        Replay.Steps.Add(step);
        Replay.RoomId = Options.RoomId;

        _history.Add(new ChatTurn(Options.Nickname, actionText));
        if (_history.Count > 20) _history.RemoveRange(0, _history.Count - 20);

        // 记进这个 AI 自己的上下文，必要时压缩（到 80% 触发）
        _memory ??= new AiMemory(Options.Nickname, Options.Model.ContextWindow);
        _memory.AddTurn(Options.Nickname, actionText);
        await TryCompactAsync();

        // AI 主动记的重点写进自己的笔记
        if (!string.IsNullOrWhiteSpace(action.Note))
        {
            _memory.AddNote(action.Note!);
            await _log($"  [{Options.Nickname}] 📝 记下：{Truncate(action.Note!, 120)}");
        }

        await _log($"  [{Options.Nickname}] {actionText} → {(ok ? "成功" : "失败")}");
        if (!string.IsNullOrWhiteSpace(action.Reasoning))
            await _log($"      思考: {Truncate(action.Reasoning!, 160)}");
    }

    private static string BuildSummary(GameSnapshot snap)
    {
        var hand = string.Join(" ", snap.Hand.Select(h => h.ToString()));
        var seats = string.Join(" | ", snap.Seats.Select(s => s.ToString()));
        return $"阶段={snap.Phase} 我=#{snap.MySeatNumber} 分={snap.MyScore} 车箱={snap.MyTrainCars} " +
               $"手牌=[{hand}] 明牌=[{string.Join(" ", snap.Market.Select(c => c.ToChinese()))}] 玩家=[{seats}]";
    }

    private static bool IsOk(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(raw);
            return doc.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == System.Text.Json.JsonValueKind.True;
        }
        catch (System.Text.Json.JsonException)
        {
            return raw.Contains("\"ok\":true", StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string ResultText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "无返回";
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(raw);
            return doc.RootElement.TryGetProperty("msg", out var msg) ? msg.GetString() ?? raw : raw;
        }
        catch (System.Text.Json.JsonException)
        {
            return raw;
        }
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    public void SaveReplay()
    {
        if (string.IsNullOrEmpty(Options.ReplayDirectory)) return;
        Replay.Directory = Options.ReplayDirectory;
        Replay.EndedAt ??= DateTimeOffset.Now;
        Replay.Save();
    }
}
