using System.Text.Json;
using RailwayTour.Core.Ai;
using RailwayTour.Core.Automation;
using RailwayTour.Core.Models;
using RailwayTour.Core.Replay;
using RailwayTour.Core.Settings;
using RailwayTour.Core.Usage;

namespace RailwayTour.Core.Engine;

/// <summary>卡坦岛机器人的配置。</summary>
public sealed class CatanBotOptions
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
    /// <summary>房主开局时设置地图（空 = 不改）。</summary>
    public string? MapSize { get; init; }
}

/// <summary>
/// 卡坦岛的一个座位：读页面 → 决策 → 操作地图/按钮。
///
/// 与铁路最大的不同：
///   - 建造要**点地图上的 SVG 坐标**（必须用真实鼠标事件，脚本 click 无效）；
///   - 动作分散在按钮 + 地图两处；
///   - 有开局放村庄/道路的免费阶段。
/// </summary>
public sealed class CatanBot : IGameBot
{
    private readonly CatanBotOptions _options;
    private readonly Func<string, CancellationToken, Task<string>> _exec;
    private readonly Func<double, double, CancellationToken, Task<bool>> _clickAt;
    private readonly Func<string, Task> _log;
    private readonly AiClient? _ai;

    private readonly List<string> _history = new();
    private readonly HashSet<int> _failedTargets = new();

    /// <summary>本回合已尝试过的强盗地块（避免反复点同一个无效格）。</summary>
    private readonly HashSet<int> _robberTried = new();
    private int _lastTargetCount = -1;
    private bool _joined;
    private bool _started;

    /// <summary>
    /// 本局是否已经设置过人数。
    ///
    /// 设过一次就不再碰：否则用户手动改人数后，房主 AI 每轮都会覆盖回去，
    /// 表现就是「人数改不了」。
    /// </summary>
    private bool _playerCountApplied;
    private CatanSnapshot? _lastSnapshot;

    /// <summary>上一次「等待/开局失败」的状态，用来避免重复刷同一行日志。</summary>
    private string? _lastWaitingLog;

    /// <summary>回放会话。</summary>
    private readonly ReplaySession _replay = new();

    /// <summary>抓当前画面（可选）。</summary>
    private readonly Func<CancellationToken, Task<byte[]?>>? _capture;

    public CatanBot(
        CatanBotOptions options,
        Func<string, CancellationToken, Task<string>> exec,
        Func<double, double, CancellationToken, Task<bool>> clickAt,
        Func<string, Task> log,
        AiClient? ai = null,
        UsageLedger? ledger = null,
        Action<UsageRecord>? onUsage = null,
        Func<CancellationToken, Task<byte[]?>>? capture = null)
    {
        _options = options;
        _exec = exec;
        _clickAt = clickAt;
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
    /// 之前这里是空实现（注释写「ktd 需要另一套」），结果卡坦岛完全没有回放。
    /// 其实复用铁路那套「一步一张图 + session.json」就够，不需要另起炉灶。
    /// </summary>
    public void SaveReplay()
    {
        try
        {
            if (_replay.Steps.Count == 0) return;
            if (string.IsNullOrEmpty(_options.ReplayDirectory)) return;

            _replay.RoomId = _options.RoomId;
            _replay.GameName = "卡坦岛";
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
            "SetupHouse" => "开局放村庄",
            "SetupRoad" => "开局放道路",
            "Playing" => _lastSnapshot.IsMyTurn ? "我的回合" : "等待对手",
            "Finished" => "已结束",
            _ => "运行中"
        },
        IsMyTurn = _lastSnapshot.IsMyTurn,
        Score = _lastSnapshot.VictoryPoints,
        OccupiedSeats = _lastSnapshot.Seats.Count(s => s.Occupied),
        IsOwner = _lastSnapshot.IsOwner,
        Finished = _lastSnapshot.Phase == "Finished"
    };

    /// <summary>推进一小步。UI 循环反复调用。</summary>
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
            await _exec(CatanScripts.EnterRoom(_options.RoomId), ct);
            await _log($"[{_options.Nickname}] 进入房间 {_options.RoomId}");
            await Task.Delay(2500, ct);
            return true;
        }

        // ---------- 入座 ----------
        if (!_joined && probe.MySeat == 0)
        {
            await _exec(CatanScripts.SetNickname(_options.Nickname), ct);

            var seat = _options.Seat > 0 ? _options.Seat : probe.JoinableSeats.FirstOrDefault();
            if (seat > 0)
            {
                var raw = await _exec(CatanScripts.SitDown(seat), ct);
                await _log($"[{_options.Nickname}] 入座 {seat}: {ResultText(raw)}");
                if (IsOk(raw)) _joined = true;
            }
            else
            {
                await _log($"[{_options.Nickname}] 没有空位，等待");
            }
            await Task.Delay(1500, ct);
            return true;
        }

        if (probe.MySeat > 0) _joined = true;

        // ---------- 房主配置 + 开局 ----------
        if (!_started && probe.IsOwner && probe.Phase is "Waiting" or "Unknown")
        {
            // 先读当前配置，确认人数真的改过来了再开局。
            // （radio 点击有时不触发 React onChange，盲目点开始会一直失败）
            var cfgRaw = await _exec(CatanScripts.ReadConfig(), ct);
            var curPlayers = ParseIntField(cfgRaw, "players");
            var occupied = probe.Seats.Count(s => s.Occupied);

            if (_options.PlayerCount > 0 && curPlayers != _options.PlayerCount && !_playerCountApplied)
            {
                // 只在「本局还没设过人数」时设一次。
                //
                // 之前每轮都检查并覆盖，用户在 app 里改完人数，
                // 房主 AI 下一轮又把它改回去，表现就是「改不了」——
                // 用户原话「匪夷所思」。
                //
                // 现在设过一次就记住，之后不再碰，把控制权交回用户。
                var raw = await _exec(CatanScripts.SetPlayerCount(_options.PlayerCount), ct);
                await _log($"[{_options.Nickname}] 人数设为 {_options.PlayerCount}（当前 {curPlayers}）: {ResultText(raw)}");
                _playerCountApplied = true;
                await Task.Delay(800, ct);
                return true;
            }

            if (!string.IsNullOrWhiteSpace(_options.MapSize))
            {
                var raw = await _exec(CatanScripts.SetMap(_options.MapSize!), ct);
                await _log($"[{_options.Nickname}] 地图设为 {_options.MapSize}: {ResultText(raw)}");
                await Task.Delay(600, ct);
            }

            // 人数够了才开局；不够就等其他人（含异地玩家）进来
            var need = _options.PlayerCount > 0 ? _options.PlayerCount : curPlayers;
            if (need > 0 && occupied < need)
            {
                // 每次只说一次，别刷屏
                if (_lastWaitingLog != $"wait:{occupied}/{need}")
                {
                    _lastWaitingLog = $"wait:{occupied}/{need}";
                    await _log($"[{_options.Nickname}] 等待玩家：已坐 {occupied}/{need} 人（纯 AI 就再加 AI）");
                }
                await Task.Delay(_options.PollIntervalMs, ct);
                return false;
            }

            // 同一状态下不要反复点开始游戏：按钮不可用说明人数/配置没到位，
            // 盲目重试只会把日志刷满。
            if (_lastWaitingLog == "start-failed")
            {
                await Task.Delay(_options.PollIntervalMs, ct);
                return false;
            }

            var start = await _exec(CatanScripts.StartGame(), ct);
            await _log($"[{_options.Nickname}] 开始游戏（{occupied}/{need} 人）: {ResultText(start)}");
            if (IsOk(start))
            {
                _started = true;
                _lastWaitingLog = null;
            }
            else
            {
                _lastWaitingLog = "start-failed";
            }
            await Task.Delay(2500, ct);
            return true;
        }

        if (probe.Phase is "SetupHouse" or "SetupRoad" or "Playing") _started = true;

        // ---------- 开局免费放置 ----------
        if (probe.Phase is "SetupHouse" or "SetupRoad")
        {
            if (!probe.IsMyTurn)
            {
                await Task.Delay(_options.PollIntervalMs, ct);
                return false;
            }
            return await HandleSetupAsync(probe, ct);
        }

        // ---------- 正常回合 ----------
        if (probe.Phase == "Playing")
        {
            if (!probe.IsMyTurn)
            {
                await Task.Delay(_options.PollIntervalMs, ct);
                return false;
            }
            return await PlayTurnAsync(probe, ct);
        }

        await Task.Delay(_options.PollIntervalMs, ct);
        return false;
    }

    // ---------------------------------------------------------------- 探测

    private async Task<CatanProbeResult?> ProbeAsync(CancellationToken ct)
    {
        var raw = await _exec(CatanProbe.ProbeScript, ct);
        var parsed = CatanProbeResult.Parse(raw);
        if (parsed == null)
            await _log($"[{_options.Nickname}] 探测返回无法解析: {Trim(raw, 160)}");
        return parsed;
    }

    // ---------------------------------------------------------------- 开局放置

    private async Task<bool> HandleSetupAsync(CatanProbeResult probe, CancellationToken ct)
    {
        var snap = probe.ToSnapshot();
        ResetFailuresIfMapChanged(snap);

        var action = await DecideAsync(snap, ct);
        if (action == null)
        {
            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }

        if (action.Op is CatanOp.PutHouse or CatanOp.PutRoad)
            return await PlaceAtAsync(probe, action.TargetIndex, action, ct);

        await Task.Delay(_options.PollIntervalMs, ct);
        return false;
    }

    // ---------------------------------------------------------------- 正常回合

    /// <summary>
    /// <summary>记一步回放：动作、思考、快照。</summary>
    private async Task RecordStepAsync(CatanAction action, CatanSnapshot snap, CancellationToken ct)
    {
        try
        {
            var step = new ReplayStep
            {
                Index = _replay.Steps.Count,
                Actor = _options.Nickname,
                ActorKind = _options.ActorKind,
                ActionText = action.ToString(),
                Reasoning = action.Reasoning,
                Result = "成功",
                Success = true,
                SnapshotSummary =
                    $"{snap.Villages.Count}村 {snap.Cities.Count}城 {snap.Roads.Count}路 · " +
                    $"资源{snap.Resources.Total}"
            };

            _replay.Steps.Add(step);
            _replay.RoomId = _options.RoomId;
            _replay.GameName = "卡坦岛";
        }
        catch
        {
            // 回放不能影响对局
        }
    }

    /// <summary>
    /// 移动强盗。掷出 7 之后必须做，否则页面一直停在「等待你移动强盗」。
    ///
    /// 踩过的坑：原来永远取 targets[0]，而强盗本来就在那块地上，
    /// 点它等于没点，页面状态不变，于是无限循环刷「移动强盗 → 已点击」。
    /// 现在排除强盗当前所在地块，并记住本回合点过的，逐个换。
    /// </summary>
    private async Task<bool> MoveRobberAsync(CancellationToken ct)
    {
        var probe = await ProbeAsync(ct);
        var raw = await _exec(CatanScripts.RobberTargets(), ct);
        var targets = ParseTargets(raw);

        // 排除强盗当前所在地块：点它不会有任何反应
        var current = probe?.Robber ?? -1;
        var candidates = targets.Where(t => t.Index != current).ToList();
        if (candidates.Count == 0) candidates = targets;

        if (candidates.Count == 0)
        {
            await _log($"[{_options.Nickname}] 强盗：没有可移动的地块");
            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }

        // 本回合内换着点，避免反复点同一个无效地块
        var pick = candidates.FirstOrDefault(t => !_robberTried.Contains(t.Index));
        if (pick.Index < 0 || _robberTried.Contains(pick.Index)) pick = candidates[0];
        _robberTried.Add(pick.Index);

        var moved = await _clickAt(pick.X, pick.Y, ct);
        await _log($"[{_options.Nickname}] 移动强盗 → 地块 {pick.Tile} ({(int)pick.X},{(int)pick.Y})" +
                   (pick.Index == current ? "（警告：这是强盗当前所在格）" : "") +
                   $" → {(moved ? "已点击" : "点击失败")}");

        if (!moved) return false;

        await Task.Delay(700, ct);

        // 移完强盗可能要选一个玩家抢牌，有确认框就点掉
        await ExecOkAsync(CatanScripts.ConfirmDialog(), ct);
        await Task.Delay(500, ct);

        var after = await ProbeAsync(ct);
        if (after != null && !after.StatusText.Contains("移动强盗", StringComparison.Ordinal))
        {
            _robberTried.Clear();
            await _log($"[{_options.Nickname}] 强盗已移动：{after.StatusText}");
            return true;
        }
        return false;
    }

    private readonly record struct MapTarget(int Index, string Tile, double X, double Y);

    private static List<MapTarget> ParseTargets(string? json)
    {
        var list = new List<MapTarget>();
        if (string.IsNullOrWhiteSpace(json)) return list;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("targets", out var arr)) return list;
            foreach (var t in arr.EnumerateArray())
            {
                var x = t.TryGetProperty("x", out var xe) ? xe.GetDouble() : 0;
                var y = t.TryGetProperty("y", out var ye) ? ye.GetDouble() : 0;
                var i = t.TryGetProperty("i", out var ie) ? ie.GetInt32() : list.Count;
                var tile = t.TryGetProperty("tile", out var te) ? te.GetString() ?? "" : "";
                list.Add(new MapTarget(i, tile, x, y));
            }
        }
        catch (JsonException)
        {
            // 解析不了就当没目标
        }
        return list;
    }

    private async Task<bool> PlayTurnAsync(CatanProbeResult probe, CancellationToken ct)
    {
        var snap = probe.ToSnapshot();
        ResetFailuresIfMapChanged(snap);

        // 掷出 7 会进入「等待你移动强盗」。不处理就会永远卡在这一步
        // （AI 只会一直掷骰子/结束回合，牌永远长不起来）。
        if (probe.StatusText.Contains("移动强盗", StringComparison.Ordinal) ||
            probe.StatusText.Contains("放置强盗", StringComparison.Ordinal))
        {
            return await MoveRobberAsync(ct);
        }

        var action = await DecideAsync(snap, ct);
        if (action == null)
        {
            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }

        await _log($"[{_options.Nickname}] 决策 → {action}");

        var ok = false;

        switch (action.Op)
        {
            case CatanOp.RollDice:
                ok = await ExecOkAsync(CatanScripts.RollDice(), ct);
                break;

            case CatanOp.EndTurn:
                ok = await ExecOkAsync(CatanScripts.EndTurn(), ct);
                if (ok)
                {
                    await Task.Delay(600, ct);
                    await ExecOkAsync(CatanScripts.ConfirmDialog(), ct);
                }
                break;

            case CatanOp.BuyDevCard:
                ok = await ExecOkAsync(CatanScripts.BuyDevCard(), ct);
                break;

            case CatanOp.BuyHouse:
            case CatanOp.BuyCity:
            case CatanOp.BuyRoad:
            {
                var what = action.Op switch
                {
                    CatanOp.BuyHouse => "house",
                    CatanOp.BuyCity => "city",
                    _ => "road"
                };
                var entered = await ExecOkAsync(CatanScripts.EnterBuildMode(what), ct);
                if (entered)
                {
                    await Task.Delay(700, ct);
                    // 进入建造模式后地图上的可放置点会变，重新探测
                    var fresh = await ProbeAsync(ct);
                    ok = fresh != null && await PlaceAtAsync(fresh, action.TargetIndex, action, ct);
                }
                break;
            }

            case CatanOp.PutHouse:
            case CatanOp.PutRoad:
                ok = await PlaceAtAsync(probe, action.TargetIndex, action, ct);
                break;

            case CatanOp.Trade:
                ok = await ExecOkAsync(CatanScripts.OpenTrade(), ct);
                break;

            case CatanOp.DiscardResource:
            {
                // 弃牌：按 AI 算好的张数点资源卡再确认。
                // 之前没有这个分支，掷出 7 就卡死在「移动强盗」上。
                var counts = action.DiscardCounts ?? new int[5];
                var res = await _exec(CatanScripts.DiscardResources(counts), ct);
                ok = IsOk(res);
                await _log($"[{_options.Nickname}] 弃牌 [{string.Join(",", counts)}]: {ResultText(res)}");
                if (ok) await Task.Delay(600, ct);
                break;
            }
        }

        if (ok)
        {
            _history.Add($"{DateTime.Now:HH:mm:ss} {action}");
            if (_history.Count > 40) _history.RemoveAt(0);

            await RecordStepAsync(action, snap, ct);
        }
        else if (action.TargetIndex is { } ti)
        {
            _failedTargets.Add(ti);
        }

        await Task.Delay(_options.ActionDelayMs, ct);
        return ok;
    }

    // ---------------------------------------------------------------- 点地图

    /// <summary>
    /// 在指定索引的目标上做一次真实点击。
    /// 卡坦岛的地图元素必须用鼠标事件，脚本 .click() 对 SVG 无效。
    /// </summary>
    private async Task<bool> PlaceAtAsync(
        CatanProbeResult probe,
        int? targetIndex,
        CatanAction action,
        CancellationToken ct)
    {
        var targets = probe.PlaceTargets;
        if (targets.Count == 0)
        {
            await _log($"[{_options.Nickname}] 没有可放置的目标");
            return false;
        }

        var idx = targetIndex ?? 0;
        if (idx < 0 || idx >= targets.Count)
        {
            await _log($"[{_options.Nickname}] 目标索引 {idx} 越界（共 {targets.Count} 个），改用 0");
            idx = 0;
        }

        var t = targets[idx];
        var clicked = await _clickAt(t.X, t.Y, ct);
        await _log($"[{_options.Nickname}] 点地图 [{idx}] ({t.X},{t.Y}) → {(clicked ? "已点击" : "点击失败")}");
        await Task.Delay(900, ct);

        var after = await ProbeAsync(ct);
        if (after == null) return false;

        var changed = after.Phase != probe.Phase ||
                      after.Resources.Total != probe.Resources.Total ||
                      after.Buildings.Villages.Count != probe.Buildings.Villages.Count ||
                      after.Buildings.Cities.Count != probe.Buildings.Cities.Count ||
                      after.Buildings.Roads.Count != probe.Buildings.Roads.Count ||
                      after.IsMyTurn != probe.IsMyTurn;

        if (changed)
        {
            await _log($"[{_options.Nickname}] 放置成功：{probe.Phase} → {after.Phase}");
            _lastSnapshot = after.ToSnapshot();
            return true;
        }

        await _log($"[{_options.Nickname}] 放置没生效（阶段仍是 {after.Phase}）");
        return false;
    }

    // ---------------------------------------------------------------- 决策

    private async Task<CatanAction?> DecideAsync(CatanSnapshot snap, CancellationToken ct)
    {
        // 本地算法：不联网、不花钱
        if (LocalBrain.IsLocal(_options.Model))
        {
            var local = CatanBrain.Decide(snap, _failedTargets);
            if (local != null)
                await _log($"[{_options.Nickname}] 本地算法 → {local}（{local.Reasoning}）");
            return local;
        }

        if (_ai == null)
        {
            await _log($"[{_options.Nickname}] 没有 AI 客户端，改用本地算法");
            return CatanBrain.Decide(snap, _failedTargets);
        }

        var userPrompt = CatanPromptBuilder.BuildUserPrompt(snap, _history);
        // AiClient 自己会把用量记进 ledger / 回调 onUsage
        var reply = await _ai.ChatAsync(_options.Model, CatanPromptBuilder.SystemPrompt, userPrompt, ct, "卡坦岛决策");

        if (reply.Success)
        {
            var action = CatanAction.Parse(reply.Content ?? string.Empty);
            if (action != null)
            {
                if (string.IsNullOrWhiteSpace(action.Reasoning))
                    action.Reasoning = Trim(reply.Content, 300);
                await _log($"[{_options.Nickname}] AI → {action}（{action.Reasoning}）");
                return action;
            }
            await _log($"[{_options.Nickname}] AI 输出无法解析 → 本地算法接管");
        }
        else
        {
            await _log($"[{_options.Nickname}] AI 调用失败: {reply.Error} → 本地算法接管");
        }

        return CatanBrain.Decide(snap, _failedTargets);
    }

    // ---------------------------------------------------------------- 工具

    private void ResetFailuresIfMapChanged(CatanSnapshot snap)
    {
        if (snap.PlaceTargets.Count == _lastTargetCount) return;
        _failedTargets.Clear();
        _lastTargetCount = snap.PlaceTargets.Count;
    }

    private async Task<bool> ExecOkAsync(string script, CancellationToken ct)
    {
        var raw = await _exec(script, ct);
        return IsOk(raw);
    }

    private static bool IsOk(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        return raw.Contains("\"ok\":true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>从脚本返回的 JSON 里抠一个整数字段。</summary>
    private static int ParseIntField(string? raw, string field)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        var m = System.Text.RegularExpressions.Regex.Match(
            raw, "\"" + System.Text.RegularExpressions.Regex.Escape(field) + "\"\\s*:\\s*(\\d+)");
        return m.Success && int.TryParse(m.Groups[1].Value, out var v) ? v : 0;
    }

    private static string ResultText(string? raw) => Trim(raw, 120);

    private static string Trim(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        s = s.Replace("\r", " ").Replace("\n", " ").Trim();
        return s.Length <= max ? s : s[..max] + "…";
    }
}
