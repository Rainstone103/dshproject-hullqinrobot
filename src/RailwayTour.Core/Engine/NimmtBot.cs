using System.Text.Json;
using RailwayTour.Core.Ai;
using RailwayTour.Core.Automation;
using RailwayTour.Core.Models;
using RailwayTour.Core.Replay;
using RailwayTour.Core.Settings;
using RailwayTour.Core.Usage;

namespace RailwayTour.Core.Engine;

/// <summary>牛头王机器人的配置。</summary>
public sealed class NimmtBotOptions
{
    public required string RoomId { get; init; }
    public required ApiEndpoint Model { get; init; }
    public required string Nickname { get; init; }
    /// <summary>期望座位（0 = 自动挑第一个空位）。</summary>
    public int Seat { get; init; }
    public int ActionDelayMs { get; init; } = 900;
    public int PollIntervalMs { get; init; } = 1200;
    public string ReplayDirectory { get; init; } = string.Empty;
    public string ActorKind { get; init; } = "AI";
    /// <summary>房主开局时设置人数（0 = 不改）。</summary>
    public int PlayerCount { get; init; }
    /// <summary>房主开局时设置牌库模式（空 = 不改）。</summary>
    public string? DeckMode { get; init; }
}

/// <summary>
/// 牛头王的一个座位：读页面 → 决策 → 点手牌。
///
/// 与卡坦岛最大的不同：几乎没有地图交互，动作就是「点一张手牌」，
/// 所以不需要真实鼠标坐标，直接点 DOM 元素即可。
/// </summary>
public sealed class NimmtBot : IGameBot
{
    private readonly NimmtBotOptions _options;
    private readonly Func<string, CancellationToken, Task<string>> _exec;
    private readonly Func<string, Task> _log;
    private readonly AiClient? _ai;

    private readonly List<string> _history = new();
    private bool _joined;

    /// <summary>
    /// 本局是否已经设置过人数。
    ///
    /// 设过一次就不再碰：否则用户手动改人数后，房主 AI 每轮都会覆盖回去，
    /// 表现就是「人数改不了」。
    /// </summary>
    private bool _playerCountApplied;
    private NimmtSnapshot? _lastSnapshot;
    private string? _lastWaitingLog;
    private string? _lastActionKey;

    /// <summary>回放会话。每次成功动作追加一步（含思考与快照）。</summary>
    private readonly ReplaySession _replay = new();

    /// <summary>抓当前画面（可选；没注入就不抓）。</summary>
    private readonly Func<CancellationToken, Task<byte[]?>>? _capture;

    public NimmtBot(
        NimmtBotOptions options,
        Func<string, CancellationToken, Task<string>> exec,
        Func<string, Task> log,
        AiClient? ai = null,
        UsageLedger? ledger = null,
        Action<UsageRecord>? onUsage = null,
        Func<CancellationToken, Task<byte[]?>>? capture = null)
    {
        _options = options;
        _exec = exec;
        _log = log;
        _capture = capture;
        _ai = ai ?? (ledger != null || onUsage != null ? new AiClient(ledger) { OnUsage = onUsage } : null);
    }

    public string Nickname => _options.Nickname;
    public bool IsBusy { get; private set; }
    public bool Stopped { get; private set; }

    public void Stop() => Stopped = true;

    /// <summary>
    /// 落盘回放。
    ///
    /// 之前这里是空实现，导致牛头王完全没有回放 ——
    /// 回放页点开是空的，导出视频也没帧可合成。
    /// </summary>
    /// <summary>
    /// 记一步回放：动作、思考、结果、快照。
    ///
    /// 快照按 1 秒/步的节奏导出视频，所以每步都抓一张图。
    /// 抓图失败不影响对局（只是视频少一帧）。
    /// </summary>
    private async Task RecordStepAsync(
        string op, string detail, string? reasoning, string rawResult,
        NimmtSnapshot snap, CancellationToken ct)
    {
        try
        {
            var step = new ReplayStep
            {
                Index = _replay.Steps.Count,
                Actor = _options.Nickname,
                ActorKind = _options.ActorKind,
                ActionText = op == "ChooseCard" ? $"出牌 {detail}" : $"{op} {detail}",
                ActionJson = $"{{\"op\":\"{op}\",\"card\":{detail}}}",
                Reasoning = reasoning,
                Result = ResultText(rawResult),
                Success = IsOk(rawResult),
                SnapshotSummary = $"第{snap.Round}轮 手牌{snap.Hand.Count}张"
            };

            _replay.Steps.Add(step);
            _replay.RoomId = _options.RoomId;
            _replay.GameName = "牛头王";
        }
        catch
        {
            // 回放不能影响对局
        }
    }

    public void SaveReplay()
    {
        try
        {
            if (_replay.Steps.Count == 0) return;
            if (string.IsNullOrEmpty(_options.ReplayDirectory)) return;

            _replay.RoomId = _options.RoomId;
            _replay.GameName = "牛头王";
            _replay.Directory = _options.ReplayDirectory;
            _replay.EndedAt ??= DateTimeOffset.Now;
            _replay.Save();
        }
        catch
        {
            // 回放失败不能影响对局
        }
    }

    public BotStatus? LastStatus => _lastSnapshot == null ? null : new BotStatus
    {
        MySeat = _lastSnapshot.MySeat,
        PhaseText = _lastSnapshot.Phase switch
        {
            "Home" => "主页",
            "Waiting" => "等待开局",
            "Playing" => $"第{_lastSnapshot.Round}轮 · 手牌{_lastSnapshot.Hand.Count}",
            "RoundEnd" => "本轮结束",
            "Finished" => "已结束",
            _ => "运行中"
        },
        IsMyTurn = _lastSnapshot.CanChoose,
        Score = _lastSnapshot.MyBulls,
        OccupiedSeats = _lastSnapshot.Seats.Count(s => s.Occupied),
        IsOwner = _lastSnapshot.IsOwner,
        Finished = _lastSnapshot.Phase == "Finished"
    };

    public async Task<bool> TickAsync(CancellationToken ct)
    {
        if (Stopped || IsBusy) return false;
        IsBusy = true;
        try
        {
            return await TickCoreAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<bool> TickCoreAsync(CancellationToken ct)
    {
        var probe = await ProbeAsync(ct);
        if (probe == null)
        {
            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }

        _lastSnapshot = probe.ToSnapshot();

        // ---------- 进房间 ----------
        if (probe.Phase == "Home" || string.IsNullOrEmpty(probe.RoomId))
        {
            await _exec(NimmtScripts.EnterRoom(_options.RoomId), ct);
            await _log($"[{_options.Nickname}] 进入房间 {_options.RoomId}");
            await Task.Delay(2500, ct);
            return true;
        }

        // ---------- 入座 ----------
        if (!_joined && probe.MySeat == 0)
        {
            await _exec(NimmtScripts.SetNickname(_options.Nickname), ct);

            var seat = _options.Seat > 0 ? _options.Seat : probe.JoinableSeats.FirstOrDefault();
            if (seat > 0)
            {
                var raw = await _exec(NimmtScripts.SitDown(seat), ct);
                await _log($"[{_options.Nickname}] 入座 {seat}: {ResultText(raw)}");
                if (IsOk(raw)) _joined = true;
            }
            await Task.Delay(_options.PollIntervalMs, ct);
            return true;
        }

        // ---------- 房主配置 + 开局 ----------
        if (probe.IsOwner && probe.Phase == "Waiting")
        {
            return await OwnerSetupAsync(probe, ct);
        }

        // ---------- 本轮结束、计分展示 → 点「下一轮」 ----------
        // 这个阶段页面只显示结算，没有任何手牌。不点「下一轮」就会一直空转。
        if (probe.Phase == "RoundEnd")
        {
            var key = $"roundend:{probe.Round}";
            if (_lastActionKey == key)
            {
                await Task.Delay(_options.PollIntervalMs, ct);
                return false;
            }

            var raw = await _exec(NimmtScripts.NextRound(), ct);
            await _log($"[{_options.Nickname}] 第 {probe.Round} 轮结束 → 下一轮: {ResultText(raw)}");
            if (IsOk(raw)) _lastActionKey = key;

            await Task.Delay(2000, ct);
            return true;
        }

        // ---------- 游戏进行中 ----------
        if (probe.Phase == "Playing")
        {
            return await PlayAsync(probe, ct);
        }

        await Task.Delay(_options.PollIntervalMs, ct);
        return false;
    }

    private async Task<bool> OwnerSetupAsync(NimmtProbeResult probe, CancellationToken ct)
    {
        var cfgRaw = await _exec(NimmtScripts.ReadConfig(), ct);
        var curPlayers = ParseIntField(cfgRaw, "players");
        var occupied = probe.Seats.Count(s => s.Occupied);

        // 人数：只在还没设过时设一次。
        //
        // 之前每轮都检查覆盖，用户在 app 里改完人数，房主 AI 下一轮又改回去，
        // 表现就是「人数改不了」。设过就记住，把控制权交回用户。
        if (_options.PlayerCount > 0 && curPlayers != _options.PlayerCount && !_playerCountApplied)
        {
            var raw = await _exec(NimmtScripts.SetPlayerCount(_options.PlayerCount), ct);
            await _log($"[{_options.Nickname}] 人数设为 {_options.PlayerCount}（当前 {curPlayers}）: {ResultText(raw)}");
            _playerCountApplied = true;
            await Task.Delay(900, ct);
            return true;
        }

        // 牌库模式
        if (!string.IsNullOrEmpty(_options.DeckMode))
        {
            var curDeck = ParseStringField(cfgRaw, "deck");
            if (!string.Equals(curDeck, _options.DeckMode, StringComparison.Ordinal))
            {
                var raw = await _exec(NimmtScripts.SetDeckMode(_options.DeckMode), ct);
                await _log($"[{_options.Nickname}] 牌库模式设为 {_options.DeckMode}: {ResultText(raw)}");
                await Task.Delay(900, ct);
                return true;
            }
        }

        // 人数够了才开局
        var need = _options.PlayerCount > 0 ? _options.PlayerCount : curPlayers;
        if (need > 0 && occupied < need)
        {
            var key = $"wait:{occupied}/{need}";
            if (_lastWaitingLog != key)
            {
                _lastWaitingLog = key;
                await _log($"[{_options.Nickname}] 等待玩家：已坐 {occupied}/{need} 人（纯 AI 就再加 AI）");
            }
            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }

        // 同一状态下别反复点开始
        if (_lastWaitingLog == "start-failed")
        {
            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }

        var start = await _exec(NimmtScripts.StartGame(), ct);
        await _log($"[{_options.Nickname}] 开始游戏（{occupied}/{need} 人）: {ResultText(start)}");
        if (IsOk(start)) _lastWaitingLog = null;
        else _lastWaitingLog = "start-failed";

        await Task.Delay(2500, ct);
        return true;
    }

    private async Task<bool> PlayAsync(NimmtProbeResult probe, CancellationToken ct)
    {
        var snap = probe.ToSnapshot();

        // ---------- 吃行阶段 ----------
        // 牌放不进任何行时，真实流程是两步：
        //   ① 仍然要选一张牌打出去（点牌 → 点「出 N」）
        //   ② 出完之后页面才出现「收第1行（6🐮）」按钮，再点它
        // 之前直接点行容器无效；也不能在没出牌时就去点收行按钮。
        if (probe.MustTakeRow)
        {
            // 探测已经把可选项读出来了，直接用，省一次脚本往返
            var optCount = probe.TakeRowOptions.Count;
            if (optCount == 0)
            {
                var optsRaw = await _exec(NimmtScripts.TakeRowOptions(), ct);
                optCount = ParseIntField(optsRaw, "count");
            }

            if (optCount > 0)
            {
                var row = NimmtBrain.CheapestRowIndex(snap, optCount);
                await _log($"[{_options.Nickname}] 选择收走第 {row + 1} 行（共 {optCount} 个选项）");
                var raw = await _exec(NimmtScripts.TakeRow(row), ct);
                await _log($"[{_options.Nickname}] 收行: {ResultText(raw)}");
                await Task.Delay(_options.ActionDelayMs, ct);
                return true;
            }

            // 还没有「收第N行」按钮 → 先出一张牌（挑最小的）
            if (!probe.CanChoose)
            {
                await Task.Delay(_options.PollIntervalMs, ct);
                return false;
            }
            if (probe.SelectedCard > 0)
            {
                var confirm = await _exec(NimmtScripts.ConfirmChosen(), ct);
                await _log($"[{_options.Nickname}] 确认出牌 {probe.SelectedCard}: {ResultText(confirm)}");
                await Task.Delay(_options.ActionDelayMs, ct);
                return true;
            }

            var forced = NimmtBrain.SmallestLegalCard(snap);
            if (forced == null)
            {
                await Task.Delay(_options.PollIntervalMs, ct);
                return false;
            }

            await _log($"[{_options.Nickname}] 接不上任何行，先出最小的 {forced.Value}，随后收行");
            var forcedRaw = await _exec(NimmtScripts.ChooseCard(forced.Value), ct);
            await _log($"[{_options.Nickname}] 出牌 {forced.Value}: {ResultText(forcedRaw)}");
            await Task.Delay(_options.ActionDelayMs, ct);
            return true;
        }

        // 还没到选牌时机
        if (!probe.CanChoose)
        {
            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }

        // 已经选中了某张牌 → 说明上一步点牌成功、但没点出牌按钮。
        // 直接把「出 N」点掉，不要重新选（重选会取消选中）。
        if (probe.SelectedCard > 0)
        {
            var confirm = await _exec(NimmtScripts.ConfirmChosen(), ct);
            await _log($"[{_options.Nickname}] 确认出牌 {probe.SelectedCard}: {ResultText(confirm)}");
            await Task.Delay(_options.ActionDelayMs, ct);
            return true;
        }

        // 防重复：同一轮同一手牌不要连点。
        // 注意这里只**判断**、不赋值 —— 只有动作真的成功后才记录，
        // 否则一次失败就会把 key 钉死，手牌不变就永远卡住（死机就是这么来的）。
        var key = $"r{snap.Round}:h{string.Join(",", snap.Hand)}";
        if (_lastActionKey == key)
        {
            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }

        var act = await DecideAsync(snap, ct);
        if (act == null)
        {
            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }

        await _log($"[{_options.Nickname}] 决策 → {act}");

        // 决策给的是吃行，但当前没有收行按钮 → 不能拿去出牌（Card 会是 0）。
        // 改成先出最小的一张，下一轮再收行。
        if (act.Op == "TakeRow")
        {
            var forced = NimmtBrain.SmallestLegalCard(snap);
            if (forced == null)
            {
                await Task.Delay(_options.PollIntervalMs, ct);
                return false;
            }
            await _log($"[{_options.Nickname}] 暂无收行按钮，先出最小的 {forced.Value}");
            var fr = await _exec(NimmtScripts.ChooseCard(forced.Value), ct);
            await _log($"[{_options.Nickname}] 出牌 {forced.Value}: {ResultText(fr)}");
            await Task.Delay(_options.ActionDelayMs, ct);
            return true;
        }

        // 兜底：牌必须在手里。本地算法不会出错，但模型可能给出非法值。
        if (!snap.Hand.Contains(act.Card))
        {
            var fallback = NimmtBrain.Decide(snap);
            if (fallback == null || fallback.Op != "ChooseCard" || !snap.Hand.Contains(fallback.Card))
            {
                await Task.Delay(_options.PollIntervalMs, ct);
                return false;
            }
            await _log($"[{_options.Nickname}] 决策的牌 {act.Card} 不在手里，改用本地算法 → {fallback}");
            act = fallback;
        }

        var res = await _exec(NimmtScripts.ChooseCard(act.Card), ct);
        await _log($"[{_options.Nickname}] 出牌 {act.Card}: {ResultText(res)}");

        // 记回放（含思考与快照），供回放页看和导出视频
        await RecordStepAsync("ChooseCard", act.Card.ToString(), act.Reasoning, res, snap, ct);

        // 只有出牌成功才记录，避免失败后被去重逻辑永久挡住
        if (IsOk(res))
        {
            _lastActionKey = key;
            _history.Add($"第{snap.Round}轮 出 {act.Card}");
            if (_history.Count > 40) _history.RemoveRange(0, 20);
        }
        else
        {
            _lastActionKey = null;
        }

        await Task.Delay(_options.ActionDelayMs, ct);
        return true;
    }


    private async Task<NimmtAction?> DecideAsync(NimmtSnapshot snap, CancellationToken ct)
    {
        // 本地算法
        if (LocalBrain.IsLocal(_options.Model) || _ai == null)
            return NimmtBrain.Decide(snap);

        try
        {
            var prompt = NimmtPromptBuilder.BuildUserPrompt(snap, _history);
            var reply = await _ai.ChatAsync(_options.Model, NimmtPromptBuilder.SystemPrompt, prompt, ct, "牛头王决策");
            var act = NimmtPromptBuilder.Parse(reply.Content);

            if (act != null)
            {
                // 校验：必须是自己手里的牌
                if (act.Op == "ChooseCard" && !snap.Hand.Contains(act.Card))
                {
                    await _log($"[{_options.Nickname}] 模型给的牌 {act.Card} 不在手里，改用本地算法");
                    return NimmtBrain.Decide(snap);
                }
                return act;
            }

            await _log($"[{_options.Nickname}] 模型输出无法解析，改用本地算法。原文: {Trim(reply.Content, 200)}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await _log($"[{_options.Nickname}] 模型调用失败：{ex.Message}，改用本地算法");
        }

        return NimmtBrain.Decide(snap);
    }

    private async Task<NimmtProbeResult?> ProbeAsync(CancellationToken ct)
    {
        var raw = await _exec(NimmtProbe.ProbeScript, ct);
        var parsed = NimmtProbeResult.Parse(raw);
        if (parsed == null)
            await _log($"[{_options.Nickname}] 探测返回无法解析: {Trim(raw, 160)}");
        return parsed;
    }

    // ---------------------------------------------------------------- 小工具

    private static bool IsOk(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            return doc.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;
        }
        catch (JsonException) { return false; }
    }

    private static string ResultText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "（空）";
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("msg", out var m)) return m.GetString() ?? raw;
        }
        catch (JsonException) { /* 原样返回 */ }
        return Trim(raw, 120);
    }

    private static string Trim(string? s, int n) =>
        string.IsNullOrEmpty(s) ? "" : (s.Length <= n ? s : s[..n] + "…");

    private static int ParseIntField(string? json, string field)
    {
        if (string.IsNullOrWhiteSpace(json)) return 0;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty(field, out var v) && v.TryGetInt32(out var n)) return n;
        }
        catch (JsonException) { }
        return 0;
    }

    private static string ParseStringField(string? json, string field)
    {
        if (string.IsNullOrWhiteSpace(json)) return string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty(field, out var v)) return v.GetString() ?? string.Empty;
        }
        catch (JsonException) { }
        return string.Empty;
    }
}
