using System.Text.Json;
using RailwayTour.Core.Ai;
using RailwayTour.Core.Automation;
using RailwayTour.Core.Models;
using RailwayTour.Core.Replay;
using RailwayTour.Core.Settings;
using RailwayTour.Core.Usage;

namespace RailwayTour.Core.Engine;

/// <summary>拉密机器人的配置。</summary>
public sealed class LmBotOptions
{
    public required string RoomId { get; init; }
    public required ApiEndpoint Model { get; init; }
    public required string Nickname { get; init; }
    public int ActionDelayMs { get; init; } = 900;
    public int PollIntervalMs { get; init; } = 1200;
    public string ReplayDirectory { get; init; } = string.Empty;
    public string ActorKind { get; init; } = "AI";

    /// <summary>房主开局时设置人数（0 = 不改）。</summary>
    public int PlayerCount { get; init; }

    /// <summary>房主开局时设置版本（空 = 不改）。</summary>
    public string? DeckMode { get; init; }
}

/// <summary>
/// 拉密的一个座位：读页面 → 算牌 → 拖拽出牌。
///
/// 拉密是纯逻辑游戏，规则引擎（LmRules）能算出最优解，
/// 所以默认走本地算法；选了在线模型也能玩。
///
/// ⚠ 两个关键实现约束（都是实测踩出来的）：
///   1. **拖拽，不是点击**。点击事件会正常触发，但页面不处理。
///   2. **必须用 CDP 真实鼠标事件**（BotBrowser.DragAtAsync），
///      而且要先放开只读守卫（否则可信事件被拦掉）。
/// </summary>
public sealed class LmBot : IGameBot
{
    private readonly LmBotOptions _options;
    private readonly Func<string, CancellationToken, Task<string>> _exec;
    private readonly Func<string, Task> _log;
    private readonly AiClient? _ai;
    private readonly Func<CancellationToken, Task<byte[]?>>? _capture;

    /// <summary>
    /// 真实鼠标**拖拽**（屏幕坐标）。
    ///
    /// 拉密是拖拽操作，不是点击 —— 实地验证：
    /// 点击事件确实触发了（pointerdown/pointerup/click 都有），
    /// 但页面毫无反应；只有拖拽才能把牌放到桌面上。
    /// </summary>
    private readonly Func<double, double, double, double, CancellationToken, Task<bool>>? _dragAt;

    private bool _joined;
    private bool _playerCountApplied;
    private bool _deckApplied;
    private LmSnapshot? _lastSnapshot;
    private string? _lastActionKey;

    /// <summary>
    /// 被页面拒绝过的出牌方案（指纹 → 时间）。
    ///
    /// 为什么需要：页面拒绝一手牌后，Bot 会摸一张再试，
    /// 手牌变了但「能组出来的牌组」往往没变 —— 于是又算出**完全一样的一手**，
    /// 再次被拒，如此循环。现场日志里
    /// `10红 12红 13红 百搭` 连试 6 次、每次间隔 13 秒，就是这么来的。
    ///
    /// 记下指纹后，规划时直接跳过这些方案，逼它换一手或老实摸牌。
    /// </summary>
    private readonly Dictionary<string, DateTime> _rejectedPlans = new();

    /// <summary>「开始游戏」不可点的日志只打一次，避免刷屏。</summary>
    private bool _startBlockedLogged;

    /// <summary>等座位坐满的轮数。</summary>
    private int _probeFailStreak;
    private string? _lastProbeError;

    private int _seatWaitRounds;

    /// <summary>「按实际人数开局」的日志只打一次。</summary>
    private bool _shrunkLogged;

    /// <summary>「牌堆已空」的日志只打一次。</summary>
    private bool _deckEmptyLogged;
    private bool _needsReset;

    private readonly ReplaySession _replay = new();

    public LmBot(
        LmBotOptions options,
        Func<string, CancellationToken, Task<string>> exec,
        Func<string, Task> log,
        AiClient? ai = null,
        UsageLedger? ledger = null,
        Action<UsageRecord>? onUsage = null,
        Func<CancellationToken, Task<byte[]?>>? capture = null,
        Func<double, double, double, double, CancellationToken, Task<bool>>? dragAt = null)
    {
        _options = options;
        _exec = exec;
        _log = log;
        _capture = capture;
        _dragAt = dragAt;
        _ai = ai ?? (ledger != null || onUsage != null ? new AiClient(ledger) { OnUsage = onUsage } : null);
    }

    public string Nickname => _options.Nickname;
    public bool IsBusy { get; private set; }
    public bool Stopped { get; private set; }

    public void Stop() => Stopped = true;

    public void SaveReplay()
    {
        try
        {
            _replay.RoomId = _options.RoomId;
            _replay.GameName = "拉密";
            _replay.Directory = _options.ReplayDirectory;
            _replay.EndedAt ??= DateTimeOffset.Now;
            _replay.Save();
        }
        catch { }
    }

    public BotStatus? LastStatus => _lastSnapshot == null ? null : new BotStatus
    {
        MySeat = _lastSnapshot.MySeat,
        PhaseText = _lastSnapshot.Phase switch
        {
            "Home" => "主页",
            "Waiting" => "等待开局",
            "Playing" => $"对局中 · 手牌{_lastSnapshot.Hand.Count}",
            "Solo" => $"单人 · 手牌{_lastSnapshot.Hand.Count}",
            "Finished" => "已结束",
            _ => "运行中"
        },
        IsMyTurn = _lastSnapshot.MyTurn,
        OccupiedSeats = _lastSnapshot.Seats.Count(s => s.Occupied),
        IsOwner = _lastSnapshot.IsOwner,
        Finished = _lastSnapshot.Phase == "Finished"
    };

    public async Task<bool> TickAsync(CancellationToken ct)
    {
        if (Stopped || IsBusy) return false;
        IsBusy = true;
        try { return await TickCoreAsync(ct); }
        catch (OperationCanceledException) { return false; }
        finally { IsBusy = false; }
    }

    private async Task<bool> TickCoreAsync(CancellationToken ct)
    {
        var snap = await ProbeAsync(ct);
        if (snap == null)
        {
            // 探针一直返回 null 就是「Bot 活着但什么都不做」——
            // 日志里只有心跳，看不出任何原因。
            // 这种情况必须说一句，否则根本没法查。
            if (++_probeFailStreak % 20 == 1)
                await _log($"[{_options.Nickname}] 读不到牌局状态（连续 {_probeFailStreak} 次），"
                         + $"当前页面 {_lastProbeError ?? "无响应"}");

            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }
        _probeFailStreak = 0;

        _lastSnapshot = snap;

        // ---------- 进房间 ----------
        if (snap.Phase == "Home")
        {
            await _exec(LmScripts.EnterRoom(_options.RoomId), ct);
            await _log($"[{_options.Nickname}] 进入房间 {_options.RoomId}");
            await Task.Delay(2500, ct);
            return true;
        }

        // ---------- 入座 ----------
        if (!_joined && snap.MySeat == 0 && snap.Phase == "Waiting")
        {
            await _exec(LmScripts.SetNickname(_options.Nickname), ct);
            var raw = await _exec(LmScripts.JoinSeat(), ct);
            await _log($"[{_options.Nickname}] 坐下: {ResultText(raw)}");
            if (IsOk(raw)) _joined = true;
            await Task.Delay(_options.PollIntervalMs, ct);
            return true;
        }

        // ---------- 房主配置 + 开局 ----------
        if (snap.IsOwner && snap.Phase == "Waiting")
            return await OwnerSetupAsync(snap, ct);

        // ---------- 对局中 ----------
        if (snap.Phase is "Playing" or "Solo")
            return await PlayAsync(snap, ct);

        await Task.Delay(_options.PollIntervalMs, ct);
        return false;
    }

    private async Task<bool> OwnerSetupAsync(LmSnapshot snap, CancellationToken ct)
    {
        var occupied = snap.Seats.Count(s => s.Occupied);

        // 人数要按「实际坐下几个人」来定，不能照抄下拉框。
        //
        // ⚠ 这是「LLM 会卡住」的真正原因之一：
        // 下拉框默认 4 人，但只加了 2 个 AI 时，页面是 4 人局却只坐 2 人，
        // 「开始游戏」永远不可点，房主 Bot 就一直卡在大厅
        //（现场连刷 15 次「已点开始游戏」，刷了 100 多秒）。
        //
        // 所以：坐了几个人就用几人局。只有用户明确要求的人数
        // 大于实际座位数时，才等一等（可能还有 AI 正在加入）。
        var want = _options.PlayerCount >= 2 ? _options.PlayerCount : occupied;

        if (occupied >= 2 && want > occupied)
        {
            // 还没坐满 —— 先等一会，别急着把人数降下来
            if (_seatWaitRounds < 12)
            {
                _seatWaitRounds++;
                await Task.Delay(_options.PollIntervalMs, ct);
                return false;
            }

            // 等太久还是没坐满 → 就用当前人数开局
            if (!_shrunkLogged)
            {
                _shrunkLogged = true;
                await _log($"[{_options.Nickname}] 只坐了 {occupied} 人，按 {occupied} 人开局");
            }
            want = occupied;
        }

        if (!_playerCountApplied && want >= 2)
        {
            var raw = await _exec(LmScripts.ConfigurePlayers(want), ct);
            _playerCountApplied = true;
            await _log($"[{_options.Nickname}] 人数设为 {want}: {ResultText(raw)}");
            await Task.Delay(_options.ActionDelayMs, ct);
            return true;
        }

        if (!_deckApplied && !string.IsNullOrWhiteSpace(_options.DeckMode))
        {
            var raw = await _exec(LmScripts.ConfigureDeck(_options.DeckMode!), ct);
            _deckApplied = true;
            await _log($"[{_options.Nickname}] 版本设为 {_options.DeckMode}: {ResultText(raw)}");
            await Task.Delay(_options.ActionDelayMs, ct);
            return true;
        }

        if (occupied >= 2)
        {
            var raw = await _exec(LmScripts.StartGame(), ct);
            var text = ResultText(raw);

            if (IsOk(raw))
            {
                await _log($"[{_options.Nickname}] 开始游戏: {text}");
                await Task.Delay(2500, ct);
                return true;
            }

            // 按钮不可点：说明座位或配置还没满足。
            // 别每轮都刷一条日志、也别死循环重试 ——
            // 现场就是这里连刷 15 次「已点开始游戏」刷了 100 秒，
            // 游戏永远开不起来，看着就像卡死了。
            if (!_startBlockedLogged)
            {
                _startBlockedLogged = true;
                await _log($"[{_options.Nickname}] 等待开局：{text}");
            }

            await Task.Delay(Math.Max(1500, _options.PollIntervalMs), ct);
            return false;
        }

        await Task.Delay(_options.PollIntervalMs, ct);
        return false;
    }

    /// <summary>
    /// 让在线模型决定这一手。
    ///
    /// 返回 null 表示「模型没给可用方案，用本地算法」。
    /// 返回空列表表示「模型明确说要摸牌」。
    ///
    /// ⚠ 模型输出必须逐条校验，任何一条不合格就整体退回本地算法：
    ///   · 牌必须真在手里（按牌面 + 张数核对）
    ///   · 每组必须是合法牌组（顺组/群组/百搭规则）
    ///   · 破冰时合计要够 30 分
    /// 模型经常给出「看起来合理但实际非法」的组合，
    /// 不校验的话会被页面反复拒绝，Bot 就卡死了。
    /// </summary>
    private async Task<List<LmPlayGroup>?> TryLlmPlanAsync(LmSnapshot snap, CancellationToken ct)
    {
        try
        {
            var prompt = LmPromptBuilder.BuildUserPrompt(snap);

            // 模型调用加独立超时。
            //
            // ⚠ 这一步不能无限等：TickAsync 用 IsBusy 串行化，
            // 模型卡住时整个 Bot 都不动，页面上这个座位就一直不落子，
            // 表现就是「LLM 会卡住」。超时立刻退回本地算法。
            using var llmCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var timeoutSec = Math.Clamp(_options.Model.TimeoutSeconds, 10, 90);
            llmCts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));

            var reply = await _ai!.ChatAsync(
                _options.Model, LmPromptBuilder.SystemPrompt, prompt, llmCts.Token, "拉密决策");

            if (!reply.Success)
            {
                await _log($"[{_options.Nickname}] 模型调用失败：{reply.Error}，改用本地算法");
                return null;
            }

            var act = LmPromptBuilder.Parse(reply.Content);
            if (act == null)
            {
                await _log($"[{_options.Nickname}] 模型输出无法解析，改用本地算法");
                return null;
            }

            if (act.Action.Equals("DrawTile", StringComparison.OrdinalIgnoreCase))
                return new List<LmPlayGroup>();

            if (act.Groups.Count == 0)
            {
                await _log($"[{_options.Nickname}] 模型没给牌组，改用本地算法");
                return null;
            }

            // ---------- 校验：牌必须真在手里 ----------
            var remaining = new List<LmTile>(snap.Hand);
            foreach (var g in act.Groups)
            {
                foreach (var t in g)
                {
                    var idx = remaining.FindIndex(h =>
                        h.Wild == t.Wild &&
                        (t.Wild || (h.Num == t.Num && h.Color == t.Color)));

                    if (idx < 0)
                    {
                        await _log($"[{_options.Nickname}] 模型用了不在手里的牌"
                                 + $"（{t.Label}），改用本地算法");
                        return null;
                    }
                    remaining.RemoveAt(idx);
                }
            }

            // ---------- 校验：每组必须合法 ----------
            foreach (var g in act.Groups)
            {
                if (!LmRules.IsValidGroup(g, out var why))
                {
                    await _log($"[{_options.Nickname}] 模型给的牌组不合法（{why}），改用本地算法");
                    return null;
                }
            }

            // ---------- 校验：破冰门槛 ----------
            if (!snap.HasBrokenIce)
            {
                var total = act.Groups.Sum(LmRules.Score);
                if (total < LmRules.BreakIceThreshold)
                {
                    await _log($"[{_options.Nickname}] 模型方案只有 {total} 分，"
                             + $"不够破冰 {LmRules.BreakIceThreshold} 分，改用本地算法");
                    return null;
                }
            }

            // 通过校验
            if (!string.IsNullOrWhiteSpace(act.Reasoning))
                await _log($"[{_options.Nickname}] 模型：{Trim(act.Reasoning, 120)}");

            return act.Groups
                .Select(g => new LmPlayGroup { Tiles = g, Source = LmGroupSource.Hand })
                .ToList();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // 模型超时（不是外部要求停止）→ 退回本地算法，绝不让 Bot 卡住
            await _log($"[{_options.Nickname}] 模型超时，改用本地算法");
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;   // 真的是外部停止，往上抛
        }
        catch (Exception ex)
        {
            await _log($"[{_options.Nickname}] 模型调用异常：{ex.Message}，改用本地算法");
            return null;
        }
    }

    private static string Trim(string s, int max) =>
        s.Length <= max ? s : s[..max] + "…";

    /// <summary>
    /// 单个牌组的指纹。用「牌面 + 分组结构」生成，
    /// 不依赖手牌顺序或坐标，所以同一组牌每次算出的指纹一致。
    /// </summary>
    private static string GroupFingerprint(LmPlayGroup g)
    {
        var hand = string.Join(",", g.Tiles
            .Select(t => $"{t.Color}:{t.Num}:{t.WildKind}")
            .OrderBy(s => s, StringComparer.Ordinal));

        // 指纹要带上「接到哪一组」。
        //
        // 只用组内手牌的话，「接牌 6橙」和「6橙 自己组新组」指纹相同，
        // 一个被拒会把另一个也拉黑；反过来，同一个 6橙 接到不同组
        // 却被当成同一个方案，导致有效的接法永远试不到。
        var target = g.AttachTo == null
            ? "new"
            : $"attach:{g.AttachTo.Y}:{string.Join("|", g.AttachTo.Tiles
                .Select(t => t.Wild ? "W" : $"{t.Color}:{t.Num}")
                .OrderBy(s => s, StringComparer.Ordinal))}";

        return $"{hand}@{target}";
    }

    /// <summary>清掉超过 10 分钟的拒绝记录，避免永久封死某些组合。</summary>
    private void PruneRejectedPlans()
    {
        if (_rejectedPlans.Count == 0) return;

        var cutoff = DateTime.UtcNow.AddMinutes(-10);
        foreach (var k in _rejectedPlans.Where(kv => kv.Value < cutoff).Select(kv => kv.Key).ToList())
            _rejectedPlans.Remove(k);
    }

    private async Task<bool> PlayAsync(LmSnapshot snap, CancellationToken ct)
    {
        if (!snap.MyTurn)
        {
            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }

        // 一回合只做一件事：出牌 或 摸牌。
        //
        // ⚠ key 必须带**回合号**。
        //
        // 原来只用「手牌数 + 桌面组数 + 已摸张数」，这三个数会在不同回合
        // 碰巧相同（摸一张又出一张就回来了），一旦相同就被当成「这回合已经做过」，
        // 直接 return —— Bot 从此再也不动。
        // 现场就是这样：12:41 之后 27 分钟没有任何动作，只剩循环心跳。
        var key = $"turn:{snap.Turn}:{snap.Hand.Count}:{snap.Board.Count}:{snap.Drawn}";
        if (_lastActionKey == key)
        {
            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }

        // 已经摆好牌、正等着确认 → 直接确认，别重算。
        //
        // 重算会把已经摆好的牌清掉重来，等于白干；
        // 而且如果页面已经在等确认，重算还会让状态更乱。
        if (snap.NeedsConfirm)
        {
            await _log($"[{_options.Nickname}] 牌已摆好，点确认");
            var pendingRaw = await _exec(LmScripts.ConfirmPlacement(), ct);
            await Task.Delay(900, ct);

            var pendingToast = await _exec(LmScripts.ReadToast(), ct);
            var pendingText = ResultText(pendingToast);
            if (pendingText.Length > 0 && pendingText.Contains("失败"))
                await _log($"[{_options.Nickname}] ⚠ 页面拒绝这手牌：{pendingText}");
            else
                await _log($"[{_options.Nickname}] 出牌成功");

            _lastActionKey = key;
            await Task.Delay(_options.ActionDelayMs, ct);
            return true;
        }

        // 掉在棋盘区与手牌区之间空隙里的牌，必须先救回来。
        //
        // 这种牌（y 在 131~139）不属于任何合法格子，但会让整盘变成非法状态：
        // 之后每一手「确认摆放」都被页面拒绝，而「清空本回合操作」也清不掉它。
        // 现场就是这样彻底卡死的 —— 棋盘上只有一张 13 在 y=132.6，
        // 两个 Bot 都不动了。
        if (snap.StrayCount > 0)
        {
            await _log($"[{_options.Nickname}] 有 {snap.StrayCount} 张牌掉在棋盘外，拖回手牌");
            await RescueStrayTilesAsync(ct);
            _lastActionKey = key;
            return true;
        }

        // 动手之前先看桌面干不干净。
        //
        // 桌上只要有一组散牌（上一手失败留下的），整盘就是非法状态，
        // 无论这一手摆得多对，「确认摆放」都会被页面拒绝。
        // 不先清掉就会一直重试、一直被拒 —— 现场就是这样空转十几手。
        //
        // ⚠ 这里必须也能识别「叠在合法组里」的失败牌。
        //
        // 拖动失败时牌会落在半格位置（实测 2@22.378,11.620，紧贴 8@20,10）。
        // 探针按「x 间距 ≤11」分组，会把它并进旁边那个合法组，
        // 于是整组变成 `7 8 2 9 10 🌝` —— 非法。
        // 只按「整组是否合法」判断的话，这种组会被当成正常组放过，
        // 然后每次确认都被拒（现场 8 次拒绝就是这么来的）。
        //
        // 所以额外查一条：牌必须落在**整格**上。半格位置一定是拖动失败留下的。
        var dirtyGroups = snap.Board
            .Where(g => g.Tiles.Count > 0)
            .Where(g => !LmRules.IsValidGroup(g.Tiles, out _)
                     || g.Tiles.Any(t => IsOffGrid(t)))
            .ToList();

        if (dirtyGroups.Count > 0)
        {
            await _log($"[{_options.Nickname}] 桌上有 {dirtyGroups.Count} 组散牌，先清空"
                     + $"（{string.Join(" ", dirtyGroups.Select(g => string.Join("", g.Tiles.Select(t => t.Label))))}）");

            await _exec(LmScripts.ResetTurn(), ct);
            await Task.Delay(800, ct);
            _lastActionKey = key;
            return true;
        }

        // 算这一手牌。
        //
        // 用 PlanPlay 而不是 FindBestPlay：前者还能「接到场上已有牌组」
        // 和「从场上牌组取牌重组」（比如场上 13,13,13,13，手里 11、12
        // 可以取一张 13 组成 11-12-13 顺组）。
        // 只会自己组新牌组的话，场上有能接的牌也接不上，手牌越摸越多。
        var localPlan = LmRules.PlanPlay(snap);
        var plan = localPlan;

        // 用在线模型时，让模型决定这一手。
        //
        // ⚠ 模型的输出必须过规则引擎这一关：
        //   牌必须真在手里、每组必须合法、破冰要够 30 分。
        // 不合格就退回本地算法 —— 绝不能因为模型抽风就让 Bot 卡住不出牌。
        if (!LocalBrain.IsLocal(_options.Model) && _ai != null)
        {
            var llmPlan = await TryLlmPlanAsync(snap, ct);
            if (llmPlan != null && llmPlan.Count > 0)
                plan = llmPlan;
            else if (llmPlan != null && llmPlan.Count == 0 && localPlan.Count > 0)
                await _log($"[{_options.Nickname}] 模型选择摸牌，改用本地算法的方案");
        }

        // 剔掉被页面拒绝过的组合。
        //
        // 注意：只剔掉**那一组**，不要清空整个方案 ——
        // 一手牌通常能组出好几组，页面可能只拒绝了其中一组。
        // 整手清掉的话 Bot 会连着好几轮「跳过」然后只能摸牌，
        // 现场就是这样卡住的。
        if (_rejectedPlans.Count > 0)
        {
            var before = plan.Count;
            plan = plan
                .Where(pg => !_rejectedPlans.ContainsKey(GroupFingerprint(pg)))
                .ToList();

            if (plan.Count < before)
                await _log($"[{_options.Nickname}] 跳过 {before - plan.Count} 个被拒过的组合");
        }

        // 全被黑名单挡掉时，退回本地算法的完整方案，
        // 否则 Bot 会一直摸牌（现场 A3 就是这样一直出不了牌）。
        if (plan.Count == 0 && localPlan.Count > 0)
        {
            plan = localPlan;
            _rejectedPlans.Clear();
            await _log($"[{_options.Nickname}] 方案全被拒过，清空黑名单重试");
        }

        // 黑名单只保留最近 10 分钟，避免永久封死某些组合
        PruneRejectedPlans();

        if (plan.Count == 0)
        {
            // 牌堆空了就别再点摸牌了 ——
            // 按钮仍然可点，点了只弹「牌堆已经空了，无法摸牌」，回合不推进。
            // 现场满屏「已摸一张牌」空转一百多回合就是这么来的。
            if (snap.DeckEmpty)
            {
                if (!_deckEmptyLogged)
                {
                    _deckEmptyLogged = true;
                    await _log($"[{_options.Nickname}] 牌堆已空，手里也没法出牌，等这一局结束");
                }
                await Task.Delay(Math.Max(1500, _options.PollIntervalMs), ct);
                return false;
            }

            var raw = await _exec(LmScripts.DrawTile(), ct);
            var ok = IsOk(raw);

            // 摸牌失败说明不是我的回合（按钮不可点）。
            // 这条日志很关键：之前 DrawTile 不检查按钮状态，
            // 一直返回「已摸一张牌」，实际一张没摸到，
            // 结果空转了几十回合，两边手牌一直是 18/19 张。
            if (!ok)
            {
                await _log($"[{_options.Nickname}] 摸牌失败：{ResultText(raw)}");
                await Task.Delay(_options.PollIntervalMs, ct);
                return false;
            }

            await _log($"[{_options.Nickname}] 出不了牌，摸一张: {ResultText(raw)}");
            _lastActionKey = key;

            // 摸完牌整理一下，下一回合定位更干净
            await _exec(LmScripts.SortHand(), ct);
            await Task.Delay(_options.ActionDelayMs, ct);
            return true;
        }

        var (placed, want) = await ExecutePlanAsync(snap, plan, ct);

        // 一张都没打算拖（全被跳过）→ 直接摸牌，别清空重算。
        //
        // 不清空重算很重要：重算会得到一模一样的方案、又全被跳过，
        // 于是每 20 秒空转一次。现场日志就是这个样子。
        if (want == 0)
        {
            await _log($"[{_options.Nickname}] 这一手全接不上，直接摸牌");
            await _exec(LmScripts.DrawTile(), ct);
            await _exec(LmScripts.SortHand(), ct);
            _lastActionKey = key;
            await Task.Delay(_options.ActionDelayMs, ct);
            return true;
        }

        if (placed < want)
        {
            await _log($"[{_options.Nickname}] ⚠ 本手没拖完整（{placed}/{want} 张），清空后摸牌");
            await _exec(LmScripts.ResetTurn(), ct);
            await Task.Delay(600, ct);
            await _exec(LmScripts.DrawTile(), ct);
            await _exec(LmScripts.SortHand(), ct);

            // 已经清过了，下一手不用再清（再点一次会让页面滚动、坐标失效）
            _needsReset = false;
            _lastActionKey = key;
            await Task.Delay(_options.ActionDelayMs, ct);
            return true;
        }

        await Task.Delay(_options.ActionDelayMs, ct);

        var confirmRaw = await _exec(LmScripts.ConfirmPlacement(), ct);
        await Task.Delay(900, ct);

        // 页面不抛异常，失败只说一句提示 —— 必须读回来
        var toast = ResultText(await _exec(LmScripts.ReadToast(), ct));

        var desc = string.Join(" + ", plan.Select(DescribeGroup));
        await _log($"[{_options.Nickname}] 出牌 {desc}（拖了 {placed} 张）: {ResultText(confirmRaw)}");

        var rejected = toast.Contains("操作失败") || toast.Contains("不能")
                    || toast.Contains("无效") || toast.Contains("请确保");

        if (rejected)
        {
            await _log($"[{_options.Nickname}] ⚠ 页面拒绝这手牌：{toast}");

            // 记下这手牌里每一个组，别再原样重试。
            // 页面拒绝后手牌会变（摸了一张），但能组的牌组往往没变，
            // 不记的话 Bot 会算出同一手、再被拒，无限循环。
            foreach (var g in plan)
                _rejectedPlans[GroupFingerprint(g)] = DateTime.UtcNow;

            // 必须立刻清空：被拒绝的牌会留在桌上变成散牌，
            // 整桌非法之后每一手都会被拒，Bot 就彻底卡死了。
            await _exec(LmScripts.ResetTurn(), ct);
            await Task.Delay(600, ct);

            // ⚠ 清一次不一定够。
            //
            // 现场出现过：点过「清空本回合操作」之后，桌上仍然留着
            // 孤零零的 `5@60,40`、`9@80,40`、`2@100,40`、`1@10,50` 几张散牌。
            // 只要这些散牌还在，整盘就是非法状态，
            // 之后每一次「确认摆放」都会被拒 —— 而 Bot 并不知道是散牌的问题，
            // 只会一遍遍重试同一手牌。
            //
            // 所以这里要核对：桌面是否已经恢复成「全是合法牌组」。
            // 不合法就再清一次，最多三次。
            for (var cleanTry = 0; cleanTry < 3; cleanTry++)
            {
                var check = await ProbeAsync(ct);
                if (check == null) break;

                var bad = check.Board
                    .Where(g => g.Tiles.Count > 0 && !LmRules.IsValidGroup(g.Tiles, out _))
                    .ToList();

                if (bad.Count == 0) break;

                await _log($"[{_options.Nickname}] 桌面还有 {bad.Count} 组散牌"
                         + $"（{string.Join(" ", bad.Select(g => string.Join("", g.Tiles.Select(t => t.Label))))}），再清一次");
                await _exec(LmScripts.ResetTurn(), ct);
                await Task.Delay(800, ct);
            }

            await _exec(LmScripts.DrawTile(), ct);
            await _exec(LmScripts.SortHand(), ct);
            _needsReset = true;
            _lastActionKey = key;
            await Task.Delay(_options.ActionDelayMs, ct);
            return true;
        }

        // 出牌后核对手牌是否真的减少了。
        //
        // 页面点「确认摆放」不报错，但牌可能并没真正落位。
        // 不核对的话，Bot 会拿着同一手牌反复「出牌」，
        // 日志看着一直在动，实际一张没出。
        await Task.Delay(700, ct);
        var afterPlay = await ProbeAsync(ct);
        if (afterPlay != null)
        {
            var delta = snap.Hand.Count - afterPlay.Hand.Count;
            if (delta <= 0 && placed > 0)
            {
                await _log($"[{_options.Nickname}] ⚠ 出牌后手牌没减少"
                         + $"（{snap.Hand.Count} → {afterPlay.Hand.Count}），判定无效");
                await _exec(LmScripts.ResetTurn(), ct);
                await Task.Delay(600, ct);
                _needsReset = true;
                _lastActionKey = key;
                await Task.Delay(_options.ActionDelayMs, ct);
                return true;
            }
            await _log($"[{_options.Nickname}] 手牌 {snap.Hand.Count} → {afterPlay.Hand.Count}");
        }

        if (toast.Length > 0)
            await _log($"[{_options.Nickname}] {toast}");

        _lastActionKey = key;
        await Task.Delay(_options.ActionDelayMs, ct);
        return true;
    }

    /// <summary>
    /// 把 plan 里的每一组拖到棋盘上，返回成功落位的张数。
    ///
    /// 实现原则：**一次只拖一张，拖完立刻验证，失败就重试**。
    ///
    /// 为什么这么笨：
    ///   拉密是 SVG 拖拽，页面在拖拽过程中会自己滚动、重排，
    ///   任何「预先算好一串坐标然后连续拖」的做法都不可靠
    ///   （实测：第一张总能成功，第二张开始坐标就失效了，
    ///    而且页面不报错、事件也确实送达，极难排查）。
    ///   所以每张牌都重新走一遍「探测 → 滚动定位 → 拖 → 验证」，
    ///   慢一点但每步都可观测、可重试。
    /// </summary>
    /// <summary>
    /// 把方案摆到棋盘上。返回 (实际拖上去的张数, 实际打算拖的张数)。
    ///
    /// 为什么要返回两个数：接不上的组会被跳过（见 ResolveTarget 的说明），
    /// 跳过的组不该算进「这一手应该拖几张」。
    /// 只按整个 plan 算的话，跳过一组就永远「没拖完整」，
    /// 于是清空、重算、又算出同一个方案、又跳过 —— 无限循环。
    /// 现场日志就是每 20 秒重复一遍 `9 10 11 + 5 5 5 + 1 1 1`，永远 9/10 张。
    /// </summary>
    private async Task<(int Placed, int Want)> ExecutePlanAsync(
        LmSnapshot snap, List<LmPlayGroup> plan, CancellationToken ct)
    {
        // 只有在「上一手拖到一半失败、桌上留了散牌」时才需要清空。
        //
        // ⚠ 这个按钮不能随便点：点一下页面会自动滚动（实测 scrollY 0→181），
        // 一滚，紧接着算出来的拖拽坐标就全部失效。
        //
        // 但**必须**在失败后清空：散牌留在桌上会让整桌变成非法
        // （页面报「请确保场上所有卡牌均为绿色的牌组」），
        // 之后每一手都会被拒绝，Bot 就彻底卡死了。
        if (_needsReset)
        {
            await _exec(LmScripts.ResetTurn(), ct);
            await Task.Delay(700, ct);
            _needsReset = false;

            // 清空后手牌会留下空位，整理一下再开始算牌
            await _exec(LmScripts.SortHand(), ct);
            await Task.Delay(250, ct);
        }

        var placed = 0;
        var want = 0;              // 实际打算拖的张数（跳过的组不算）
        var newRowIndex = 0;
        var used = new Dictionary<string, int>();

        // 本回合内已经预定出去的格子。
        //
        // 同一回合要出好几组牌，但快照（snap.Board）里还没有这些新牌，
        // 不记下来的话每组都会算到同一个空位，结果几组牌全摞在一起 ——
        // 页面会把它们连成一大组，直接判非法。
        var reserved = new List<(int X, int Y)>();

        foreach (var pg in plan)
        {
            if (ct.IsCancellationRequested) break;

            // ⚠ 每组开始前重新探一次棋盘。
            //
            // 传进来的 snap 是「本回合刚开始时」的快照，但前几组牌已经拖上去了，
            // 棋盘早就变了。继续拿旧 snap 算空位，后面的组就会算到刚被占掉的格子，
            // 两组摞在一起 → 页面判非法 → 整手作废、反复重试。
            // 现场 `[AI] 本手没拖完整（0/8 张）` 就是这么来的。
            var live = await ProbeAsync(ct) ?? snap;

            // 接牌要在**当前**棋盘上重新找到那一组。
            //
            // pg.AttachTo 里的 X/Y 是「算方案时」的快照坐标。等真正拖牌时，
            // 页面可能已经重排过（别的组接了牌、组内加了百搭），
            // 旧坐标指的那一组可能已经不在那儿了 —— 拖过去就是非法落点，
            // 页面报「场上所有卡牌均为绿色的牌组」，然后整手作废。
            // 现场 14 次接牌被拒、同一方案反复重试就是这么来的。
            if (pg.AttachTo != null)
            {
                var fresh = LmRules.FindGroupOnBoard(live, pg.AttachTo);
                if (fresh != null) pg.AttachTo = fresh;
            }

            // 重组的「场上那张牌」也要用最新坐标。
            // 拿旧坐标去拖，会拖错牌 —— 那就不只是这一手失败，
            // 整个棋盘都被弄乱，后面每一手都跟着失败。
            if (pg.MergeWithSteal && pg.StealTile != null)
            {
                var freshTile = LmRules.FindTileOnBoard(live, pg.StealTile);
                if (freshTile != null) pg.StealTile = freshTile;
            }

            var target = ResolveTarget(live, pg, newRowIndex);

            // 接不上（左右都放不下）→ 跳过这一组，绝不乱放。
            if (target == null)
            {
                await _log($"[{_options.Nickname}] 跳过接不上的 {string.Join(" ", pg.Tiles.Select(t => t.Label))}"
                         + $"（目标组左右都没位置）");
                continue;
            }

            // 这一组确定要拖了，把它算进「打算拖几张」
            want += pg.Tiles.Count + (pg.MergeWithSteal ? 1 : 0);

            var (boardY, startCol) = target.Value;
            if (pg.AttachTo == null)
            {
                // 新牌组：按「这一组实际要占几格」找一个连续空位。
                //
                // 不能只找空行 —— 实测棋盘会长成这样：
                //   第1行 x=10..40 被占、第2行 x=10..30 被占、第3行 x=10..30 被占
                // 每行都「有牌」但右侧大片空着，只按行找会一路换行直到全撞格。
                var slot = LmRules.FindFreeSlot(live, pg.Tiles.Count, reserved);
                boardY = slot.Row;
                startCol = slot.Col;
                newRowIndex++;

                // 落点算错时要有据可查：把选中的格子、以及棋盘上已占的格子
                // 一起记下来，才能判断是 FindFreeSlot 算错了还是坐标本身不准。
                var occupiedSample = live.Board
                    .SelectMany(g => g.Tiles)
                    .Select(t => $"({(int)(Math.Round(t.X / 10) * 10)},{(int)(Math.Round(t.Y / 10) * 10)})")
                    .Distinct()
                    .Take(24);

                await _log($"[{_options.Nickname}] 落点 第{newRowIndex}组 "
                         + $"{string.Join(" ", pg.Tiles.Select(t => t.Label))} → "
                         + $"({startCol},{boardY})；棋盘占用 {string.Join(" ", occupiedSample)}");

                // 记下这一组占用的格子（含左右各一格空隙）
                for (var k = -1; k <= pg.Tiles.Count; k++)
                    reserved.Add((startCol + k * 10, boardY));
            }
            else
            {
                // 接牌同样要占格子，必须记进 reserved。
                //
                // ⚠ 漏了这一步的后果：同一回合里「接牌 11黑」和新建群组
                // 「5红 5黑 5橙」会被算到同一个空位，两组摞在一起，
                // 页面判「场上所有卡牌均为绿色的牌组」，整手作废。
                // 现场就是这三张 5 反复被拒、反复重试。
                for (var k = 0; k < pg.Tiles.Count; k++)
                    reserved.Add((startCol + k * 10, boardY));
            }

            // ---- 重组：先把场上那张牌拖到空地 ----
            if (pg.MergeWithSteal && pg.StealTile != null)
            {
                if (!await StealTileAsync(pg, boardY, startCol, ct)) return (placed, want);
                placed++;
                startCol += 10;
            }

            // ---- 手牌逐张拖过去 ----
            //
            // ⚠ 必须先把组内牌按「摆到棋盘上的实际顺序」排好。
            //
            // 引擎 FindAllGroups 挑牌时只保证**组合合法**，不保证顺序：
            // 它挑出的 `9 11 12 🌝`（🌝 代表 10）在逻辑上等于 9-10-11-12，
            // 但按原顺序摆到棋盘上就是 `9 11 12 百搭` —— 页面按位置读牌面，
            // 于是这组变成 9,11,12,13，非法。
            // 现场就是这样：日志写「出牌 9橙 11橙 12橙 百搭」，
            // 棋盘上真的成了 `9 11 12 🌝`，整组作废。
            var ordered = LmRules.OrderForPlacement(pg.Tiles);

            for (var i = 0; i < ordered.Count; i++)
            {
                if (ct.IsCancellationRequested) return (placed, want);

                var tile = ordered[i];
                var tileKey = $"{tile.Num}:{tile.Color}:{tile.Wild}";
                used.TryGetValue(tileKey, out var skip);

                var landed = await DragOneTileAsync(
                    tile, ColorKey(tile.Color), skip, startCol + i * 10, boardY, ct);

                // 每拖完一张就整理一次手牌。
                //
                // 手牌被拖走一张后会留下空位（截图里就是 1 _ 2 _ 5 _ 8 _ 12 这样
                // 一个个洞）。不整理的话：
                //   · 下一张牌的定位要跳过这些洞，容易找错位置
                //   · 手牌换行（超过 13 张换第二行）的判断也会错
                // 整理后牌会靠拢，坐标干净很多。
                if (landed)
                    await _exec(LmScripts.SortHand(), ct);

                // 落点被已有牌占着 → 重新找一个空位重试。
                //
                // 这比「精确算出空位」更可靠：棋盘占用会随手牌拖动、
                // 页面重排而变，任何预先算好的坐标都可能已经过期。
                if (!landed && pg.AttachTo == null)
                {
                    for (var attempt = 0; attempt < 6 && !landed; attempt++)
                    {
                        if (ct.IsCancellationRequested) return (placed, want);

                        // 每次都重新探测，按最新棋盘找空位
                        var fresh2 = await ProbeAsync(ct);
                        if (fresh2 == null) break;

                        var alt = LmRules.FindFreeSlot(fresh2, pg.Tiles.Count, reserved);
                        if (alt.Row == boardY && alt.Col == startCol + i * 10) continue;

                        landed = await DragOneTileAsync(
                            tile, ColorKey(tile.Color), skip, alt.Col + i * 10, alt.Row, ct);

                        if (landed)
                        {
                            boardY = alt.Row;
                            startCol = alt.Col;
                            for (var k = -1; k <= pg.Tiles.Count; k++)
                                reserved.Add((startCol + k * 10, boardY));
                            await _log($"[{_options.Nickname}] 换位成功：改放到 row={alt.Row} col={alt.Col}");
                        }
                    }
                }

                if (landed)
                {
                    placed++;
                    used[tileKey] = skip + 1;
                }
                else
                {
                    // 这一张反复重试都放不上去 → 整手作废。
                    // 绝不带着残牌去「确认摆放」：散牌会让整桌非法。
                    await _log($"[{_options.Nickname}] ⚠ {tile} 重试后仍未落位，放弃本手");
                    return (placed, want);
                }
            }
        }

        return (placed, want);
    }

    /// <summary>
    /// 拖**一张**牌到指定棋盘格，带验证和重试。
    ///
    /// 每次尝试都重新探测页面、重新滚动定位 —— 不复用上一次的坐标，
    /// 因为页面在两次尝试之间几乎必然变过（滚动、重排、手牌重排）。
    /// </summary>
    private async Task<bool> DragOneTileAsync(
        LmTile tile, string colorKey, int skip, int slotX, int slotY, CancellationToken ct)
    {
        const int maxAttempts = 3;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            if (ct.IsCancellationRequested) return false;

            // 1) 探测：确认这张牌还在手里（前一次可能已经拖走了）
            var before = await ProbeAsync(ct);
            if (before == null) return false;

            var beforeCount = before.Hand.Count(h =>
                h.Num == tile.Num && h.Color == tile.Color && h.Wild == tile.Wild);

            if (beforeCount <= skip)
            {
                // 手里已经没有第 skip+1 张了 —— 说明它其实已经拖出去了
                return true;
            }

            var beforeBoard = before.Board.Sum(g => g.Tiles.Count);

            // 2) 一次调用同时拿「手牌起点」和「棋盘终点」，保证同一坐标基准
            var pairRaw = await _exec(
                LmScripts.LocatePairForDrag(tile.Num, colorKey, tile.Wild, skip, slotX, slotY), ct);

            if (!TryParsePair(pairRaw, out var sx, out var sy, out var dx, out var dy))
            {
                await _log($"[{_options.Nickname}] ⚠ 第{attempt}次定位失败：{ResultText(pairRaw)}");
                await Task.Delay(600, ct);
                continue;
            }

            // 3) 拖
            var ok = _dragAt != null && await _dragAt(sx, sy, dx, dy, ct);
            await Task.Delay(700, ct);

            // 4) 验证：手牌少了 或 桌面多了，都算成功
            var after = await ProbeAsync(ct);
            if (after == null)
            {
                if (ok) return true;
                continue;
            }

            var afterCount = after.Hand.Count(h =>
                h.Num == tile.Num && h.Color == tile.Color && h.Wild == tile.Wild);
            var afterBoard = after.Board.Sum(g => g.Tiles.Count);

            if (afterCount < beforeCount || afterBoard > beforeBoard)
                return true;

            await _log($"[{_options.Nickname}] ⚠ {tile} 第{attempt}次没拖上去"
                     + $"（({sx:0},{sy:0})→({dx:0},{dy:0})，手牌 {beforeCount}→{afterCount}，桌面 {beforeBoard}→{afterBoard}）");

            await Task.Delay(500, ct);
        }

        return false;
    }

    /// <summary>
    /// 这张牌是不是没落在整格上。
    ///
    /// 正常摆牌一定落在 10 的整数倍（格子间距 10）。
    /// 拖动失败时牌会停在半格位置 —— 实测 `2@22.378,11.620`，
    /// 紧贴着旁边的 `8@20,10`，探针按「x 间距 ≤11」把它并进了那个合法组，
    /// 整组变成 `7 8 2 9 10 🌝`，非法。
    ///
    /// 这种牌留在棋盘上，之后每一手「确认摆放」都会被页面拒绝。
    /// 只能靠「不在整格上」这条把它揪出来清掉。
    /// </summary>
    private static bool IsOffGrid(LmTile t)
    {
        static bool OnGrid(double v) => Math.Abs(v - Math.Round(v / 10) * 10) < 1.5;

        // 坐标全是 0 表示没读到坐标（单元测试），不算散牌
        if (t.X == 0 && t.Y == 0) return false;

        return !OnGrid(t.X) || !OnGrid(t.Y);
    }

    /// <summary>
    /// 把掉在棋盘外空隙里的牌拖回手牌。
    ///
    /// 这些牌（y 在 131~139）会让整盘变成非法状态，
    /// 「清空本回合操作」清不掉，只能手动拖回手牌区。
    /// </summary>
    private async Task RescueStrayTilesAsync(CancellationToken ct)
    {
        var raw = await _exec(LmScripts.RescueStrayTiles(), ct);
        if (!IsOk(raw))
        {
            await _log($"[{_options.Nickname}] 找散牌失败：{ResultText(raw)}");
            return;
        }

        var json = ExtractJson(raw);
        if (json == null) return;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("tiles", out var tiles)) return;

            var dx = doc.RootElement.GetProperty("dx").GetDouble();
            var dy = doc.RootElement.GetProperty("dy").GetDouble();

            foreach (var t in tiles.EnumerateArray())
            {
                if (ct.IsCancellationRequested) return;
                var sx = t.GetProperty("sx").GetDouble();
                var sy = t.GetProperty("sy").GetDouble();

                if (_dragAt != null)
                    await _dragAt(sx, sy, dx, dy, ct);

                await Task.Delay(400, ct);
            }

            await _exec(LmScripts.SortHand(), ct);
        }
        catch (Exception ex)
        {
            await _log($"[{_options.Nickname}] 救散牌出错：{ex.GetBaseException().Message}");
        }
    }

    /// <summary>
    /// 算这一组该放到棋盘的哪一行、从第几列开始。
    ///
    /// 返回 null 表示「这一组接不上，跳过它」。
    /// 接牌语义就是接到那一组上；接不上时绝不能换个地方放，
    /// 那会把单张牌变成散牌，整盘直接非法。
    /// </summary>
    private static (int BoardY, int StartCol)? ResolveTarget(
        LmSnapshot snap, LmPlayGroup pg, int newRowIndex)
    {
        if (pg.AttachTo == null)
            return (LmRules.NextBoardRow(snap, newRowIndex), LmRules.FirstFreeCol(snap));

        var y = (int)(Math.Round(pg.AttachTo.Y / 10) * 10);

        // ⚠ y 必须落在棋盘区内（0..130）。
        //
        // 现场出过一张牌被拖到 y=132.6 —— 在棋盘下边界之外、手牌区之上。
        // 探针按「y<135 算棋盘」把它当成棋盘牌，于是棋盘上多出一张
        // 孤零零的 13，整盘非法，之后每次「确认摆放」都被拒。
        // 而「清空本回合操作」也清不掉它（它不在任何合法位置上）。
        y = Math.Clamp(y, LmRules.AllBoardRows().First(), LmRules.AllBoardRows().Last());

        var xs = pg.AttachTo.Tiles.Select(t => t.X).ToList();
        if (xs.Count == 0) return null;

        var nums = pg.AttachTo.Tiles.Where(t => !t.Wild).Select(t => t.Num).ToList();
        var isSet = nums.Count > 0 && nums.All(n => n == nums[0]);

        if (isSet || pg.AttachAtEnd)
        {
            // 接末尾：夹在棋盘内。
            // 不算边界的话会算出 x=130，鼠标拖到棋盘外，落点无效。
            var col = (int)(Math.Round(xs.Max() / 10) * 10) + 10;

            // ⚠ 落点右边必须留一格空，否则这一组会贴住右边另一组。
            //
            // 现场后果：组3 是 `7 🌝 9 10 11`，右边 x=60 紧挨着另一组 `1 2 3 4 5 6`。
            // 两者只差一格，探针按「同 y 且 x 连续」分组，把它们连成了
            // `7 🌝 9 10 11 1 2 3 4 5 6` —— 非法组，整行全废。
            // 之后无论怎么接牌都被页面拒绝。
            var blocked = snap.Board
                .SelectMany(g => g.Tiles)
                .Any(t => (int)(Math.Round(t.Y / 10) * 10) == y
                          && (int)(Math.Round(t.X / 10) * 10) > col
                          && (int)(Math.Round(t.X / 10) * 10) <= col + pg.Tiles.Count * 10);

            if (blocked)
            {
                // 右边太挤，这一组接不上去。
                //
                // ⚠ 绝不能「换个新位置放」—— 那等于把一张牌扔到空地上，
                // 变成孤零零的散牌，整盘直接非法。
                // 现场截图里满地散着的 `7`、`12`、`9`、`4` 就是这么来的，
                // 用户的原话是「开始瞎放牌了」。
                // 接不上就放弃这一组，让调用方跳过。
                return null;
            }

            return (y, Math.Clamp(col, LmRules.MinBoardCol, LmRules.MaxBoardCol));
        }
        // 接头部：往左让出本组张数
        var col2 = (int)(Math.Round(xs.Min() / 10) * 10) - pg.Tiles.Count * 10;

        // ⚠ 接组头同样要检查左边有没有别的组，以及是否被夹到棋盘边界。
        //
        // 两个坑叠在一起：
        //   1. 左边紧挨着另一组 → 接上去两组粘连，探针把它们读成一组，整行非法
        //   2. Math.Max(MinBoardCol, col2) 会把落点硬夹到 x=10，
        //      但 x=10 可能已经有牌，拖过去就是「这里已经有牌了」
        //
        // 现场表现：`[接牌 6橙] + [接牌 5蓝]` 反复被拒十几次，
        // 同一个方案一直重试。
        var leftBlocked = col2 < LmRules.MinBoardCol;

        if (!leftBlocked)
        {
            // 左边一格（col2 - 10）必须空着，否则会贴住左边的组
            leftBlocked = snap.Board
                .SelectMany(g => g.Tiles)
                .Any(t => (int)(Math.Round(t.Y / 10) * 10) == y
                          && (int)(Math.Round(t.X / 10) * 10) >= col2 - 10
                          && (int)(Math.Round(t.X / 10) * 10) < col2);
        }

        if (leftBlocked)
        {
            // 左边放不下 → 放弃这一组。
            // 同上面的理由：换个位置放就等于把单张牌扔到空地，制造散牌。
            return null;
        }

        return (y, col2);
    }

    /// <summary>
    /// 新牌组起始列。
    ///
    /// ⚠ 是 0，不是 10。棋盘网格的 path 是 `m0,0h130v130h-130z`，
    /// 第 0 列就是正常可用的格子（见 LmRules.AllBoardRows 的说明）。
    /// 之前误以为「落在 0 会压边界」，白白浪费了最左边一列。
    /// </summary>
    private const int FirstFreeCol = 0;

    /// <summary>重组桌面：把场上某张牌拖到空地，准备跟手牌拼成新组。</summary>
    private async Task<bool> StealTileAsync(
        LmPlayGroup pg, int boardY, int startCol, CancellationToken ct)
    {
        var steal = pg.StealTile!;

        var locRaw = await _exec(
            LmScripts.LocateBoardTile(steal.Num, ColorKey(steal.Color), steal.Wild), ct);
        if (!TryParsePoint(locRaw, out var sx, out var sy))
        {
            await _log($"[{_options.Nickname}] ⚠ 场上找不到 {steal}：{ResultText(locRaw)}");
            return false;
        }

        var slotRaw = await _exec(LmScripts.LocateBoardSlot(startCol, boardY), ct);
        if (!TryParsePoint(slotRaw, out var dx, out var dy)) return false;

        await _log($"[{_options.Nickname}] 重组：场上 {steal} ({sx:0},{sy:0}) → ({dx:0},{dy:0})");
        var ok = _dragAt != null && await _dragAt(sx, sy, dx, dy, ct);
        await Task.Delay(500, ct);
        return ok;
    }

    private static string DescribeGroup(LmPlayGroup p)
    {
        var body = string.Join(" ", p.Tiles.Select(t => t.ToString()));
        if (p.MergeWithSteal && p.StealTile != null)
            return $"[重组 {body}+场上{p.StealTile}]";
        if (p.AttachTo != null)
            return $"[接牌 {body}]";
        return body;
    }

    // ---------------------------------------------------------------- 探测

    private async Task<LmSnapshot?> ProbeAsync(CancellationToken ct)
    {
        try
        {
            var raw = await _exec(LmProbe.ProbeScript, ct);
            if (string.IsNullOrWhiteSpace(raw))
            {
                _lastProbeError = "探针返回空";
                return null;
            }

            var json = ExtractJson(raw);
            if (json == null)
            {
                _lastProbeError = "解析不出 JSON: " + Trim(raw, 160);
                return null;
            }

            var dto = JsonSerializer.Deserialize<LmProbeDto>(json, JsonOpts);
            var snap = dto?.ToSnapshot();
            if (snap == null) _lastProbeError = "DTO 为空: " + Trim(json, 160);
            return snap;
        }
        catch (Exception ex)
        {
            _lastProbeError = "探针异常: " + ex.GetBaseException().Message;
            return null;
        }
    }

    private static string? ExtractJson(string raw)
    {
        var s = raw.Trim();
        if (s.StartsWith('{')) return s;

        try
        {
            using var doc = JsonDocument.Parse(s);
            if (doc.RootElement.TryGetProperty("result", out var r))
            {
                var inner = r.GetString();
                if (!string.IsNullOrWhiteSpace(inner) && inner.TrimStart().StartsWith('{'))
                    return inner;
            }
        }
        catch { }

        return null;
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static bool IsOk(string raw) =>
        raw.Contains("\"ok\":true", StringComparison.OrdinalIgnoreCase) ||
        raw.Contains("\"ok\": true", StringComparison.OrdinalIgnoreCase);

    private static bool TryParsePoint(string raw, out double x, out double y)
    {
        x = y = 0;
        try
        {
            var json = ExtractJson(raw);
            if (json == null) return false;

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("sx", out var sxE) || !root.TryGetProperty("sy", out var syE))
                return false;

            x = sxE.GetDouble();
            y = syE.GetDouble();
            return true;
        }
        catch { return false; }
    }

    /// <summary>解析「手牌起点 + 棋盘终点」一次返回的坐标。</summary>
    private static bool TryParsePair(
        string raw, out double sx, out double sy, out double dx, out double dy)
    {
        sx = sy = dx = dy = 0;
        try
        {
            var json = ExtractJson(raw);
            if (json == null) return false;

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (!root.TryGetProperty("ok", out var okE) || !okE.GetBoolean()) return false;
            if (!root.TryGetProperty("sx", out var sxE)) return false;
            if (!root.TryGetProperty("sy", out var syE)) return false;
            if (!root.TryGetProperty("dx", out var dxE)) return false;
            if (!root.TryGetProperty("dy", out var dyE)) return false;

            sx = sxE.GetDouble();
            sy = syE.GetDouble();
            dx = dxE.GetDouble();
            dy = dyE.GetDouble();
            return true;
        }
        catch { return false; }
    }

    private static string ResultText(string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("msg", out var m))
                return m.GetString() ?? raw;
        }
        catch { }
        return raw.Length > 120 ? raw[..120] : raw;
    }

    private static string ColorKey(LmColor c) => c switch
    {
        LmColor.Red => "red",
        LmColor.Black => "black",
        LmColor.Blue => "blue",
        LmColor.Orange => "orange",
        _ => "wild"
    };
}

/// <summary>探测脚本返回的原始 DTO。</summary>
internal sealed class LmProbeDto
{
    public string Phase { get; set; } = "Unknown";
    public string RoomId { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public bool Solo { get; set; }
    public int MySeat { get; set; }
    public bool IsOwner { get; set; }
    public bool MyTurn { get; set; }
    public bool NeedsConfirm { get; set; }
    public int Drawn { get; set; }
    public int Turn { get; set; }
    public bool HasBrokenIce { get; set; }
    public bool DeckEmpty { get; set; }
    public int StrayCount { get; set; }
    public string DeckMode { get; set; } = string.Empty;
    public List<LmTileDto> Hand { get; set; } = new();
    public List<LmBoardGroupDto> Board { get; set; } = new();
    public List<LmSeat> Seats { get; set; } = new();
    public List<string> AvailableActions { get; set; } = new();
    public List<string> Buttons { get; set; } = new();
    public string StatusText { get; set; } = string.Empty;

    public LmSnapshot ToSnapshot() => new()
    {
        Phase = Phase,
        RoomId = RoomId,
        Url = Url,
        Solo = Solo,
        MySeat = MySeat,
        IsOwner = IsOwner,
        MyTurn = MyTurn,
        NeedsConfirm = NeedsConfirm,
        Drawn = Drawn,
        Turn = Turn,
        HasBrokenIce = HasBrokenIce,
        DeckEmpty = DeckEmpty,
        StrayCount = StrayCount,
        DeckMode = DeckMode,
        Hand = Hand.Select(h => h.ToTile()).ToList(),
        Board = Board.Select(b => new LmBoardGroup
        {
            Index = b.Index,
            Y = b.Y,
            Tiles = b.Tiles.Select(t => t.ToTile()).ToList()
        }).ToList(),
        Seats = Seats,
        AvailableActions = AvailableActions,
        Buttons = Buttons,
        StatusText = StatusText
    };
}

internal sealed class LmTileDto
{
    public int Num { get; set; }
    public string Label { get; set; } = string.Empty;
    public string Color { get; set; } = "unknown";
    public bool Wild { get; set; }
    public string WildKind { get; set; } = "none";
    public double X { get; set; }
    public double Y { get; set; }

    public LmTile ToTile() => new()
    {
        Num = Num,
        Label = Label,
        Color = Color switch
        {
            "red" => LmColor.Red,
            "black" => LmColor.Black,
            "blue" => LmColor.Blue,
            "orange" => LmColor.Orange,
            "wild" => LmColor.Wild,
            _ => LmColor.Unknown
        },
        Wild = Wild,
        WildKind = WildKind switch
        {
            "normal" => LmWildKind.Normal,
            "double" => LmWildKind.Double,
            "colorChange" => LmWildKind.ColorChange,
            "mirror" => LmWildKind.Mirror,
            "unknown" => LmWildKind.Unknown,
            _ => Wild ? LmWildKind.Normal : LmWildKind.None
        },
        X = X,
        Y = Y
    };
}

internal sealed class LmBoardGroupDto
{
    public int Index { get; set; }
    public double Y { get; set; }
    public List<LmTileDto> Tiles { get; set; } = new();
}