using System.Text.Json;
using RailwayTour.Core.Ai;
using RailwayTour.Core.Automation;
using RailwayTour.Core.Models;
using RailwayTour.Core.Replay;
using RailwayTour.Core.Settings;
using RailwayTour.Core.Usage;

namespace RailwayTour.Core.Engine;

/// <summary>截码战机器人的配置。</summary>
public sealed class JmzBotOptions
{
    public required string RoomId { get; init; }
    public required ApiEndpoint Model { get; init; }
    public required string Nickname { get; init; }
    public int ActionDelayMs { get; init; } = 900;
    public int PollIntervalMs { get; init; } = 1200;
    public string ReplayDirectory { get; init; } = string.Empty;
    public string ActorKind { get; init; } = "AI";

    /// <summary>房主开局时设置人数（0 = 不改）。截码战最少 4 人。</summary>
    public int PlayerCount { get; init; }
}

/// <summary>
/// 截码战的一个座位：读页面 → 决策 → 填线索/点数字。
///
/// 和牛头王类似，几乎没有坐标交互，动作都是点 DOM 元素。
/// 难点在**决策**：线索要拿捏「队友能解、对手解不出」。
/// </summary>
public sealed class JmzBot : IGameBot
{
    private readonly JmzBotOptions _options;
    private readonly Func<string, CancellationToken, Task<string>> _exec;
    private readonly Func<string, Task> _log;
    private readonly AiClient? _ai;

    /// <summary>历史线索记录（每轮一条），是解码阶段最重要的推理材料。</summary>
    private readonly List<string> _history = new();

    /// <summary>本局已经提交过的线索（用于避免重复用词）。</summary>
    private readonly List<string> _usedClues = new();

    private bool _joined;
    private bool _playerCountApplied;
    private JmzSnapshot? _lastSnapshot;
    private string? _lastActionKey;

    private readonly ReplaySession _replay = new();

    public JmzBot(
        JmzBotOptions options,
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
        _ai = ai ?? (ledger != null || onUsage != null ? new AiClient(ledger) { OnUsage = onUsage } : null);
    }

    public string Nickname => _options.Nickname;
    public bool IsBusy { get; private set; }
    public bool Stopped { get; private set; }

    public void Stop() => Stopped = true;

    /// <summary>
    /// 把回放落盘（幂等）。
    ///
    /// 即使一局没打完也要写：用户可能在回放页看「中途退出」的局面。
    /// 失败不能影响对局，所以整段包在 try 里。
    /// </summary>
    public void SaveReplay()
    {
        try
        {
            _replay.RoomId = _options.RoomId;
            _replay.GameName = "截码战";
            _replay.Directory = _options.ReplayDirectory;
            _replay.EndedAt ??= DateTimeOffset.Now;
            _replay.Save();
        }
        catch
        {
            // 回放失败不影响对局
        }
    }

    public BotStatus? LastStatus => _lastSnapshot == null ? null : new BotStatus
    {
        MySeat = _lastSnapshot.MySeat,
        PhaseText = _lastSnapshot.Phase switch
        {
            "Home" => "主页",
            "Waiting" => "等待开局",
            "WriteClues" => $"第{_lastSnapshot.Round}轮 · 写线索",
            "Decode" => $"第{_lastSnapshot.Round}轮 · 解码",
            "Settle" => $"第{_lastSnapshot.Round}轮 · 结算",
            "Finished" => "已结束",
            _ => "运行中"
        },
        IsMyTurn = _lastSnapshot.Phase is "WriteClues" or "Decode",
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
            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }

        _lastSnapshot = snap;

        // ---------- 进房间 ----------
        if (snap.Phase == "Home" || string.IsNullOrEmpty(snap.RoomId))
        {
            await _exec(JmzScripts.EnterRoom(_options.RoomId), ct);
            await _log($"[{_options.Nickname}] 进入房间 {_options.RoomId}");
            await Task.Delay(2500, ct);
            return true;
        }

        // ---------- 入座 ----------
        if (!_joined && snap.MySeat == 0)
        {
            await _exec(JmzScripts.SetNickname(_options.Nickname), ct);
            var raw = await _exec(JmzScripts.JoinSeat(), ct);
            await _log($"[{_options.Nickname}] 坐下: {ResultText(raw)}");
            if (IsOk(raw)) _joined = true;
            await Task.Delay(_options.PollIntervalMs, ct);
            return true;
        }

        // ---------- 房主配置 + 开局 ----------
        if (snap.IsOwner && snap.Phase == "Waiting")
            return await OwnerSetupAsync(snap, ct);

        // ---------- 写线索 ----------
        if (snap.Phase == "WriteClues")
            return await WriteCluesAsync(snap, ct);

        // ---------- 解码 ----------
        if (snap.Phase == "Decode")
            return await DecodeAsync(snap, ct);

        // ---------- 结算 ----------
        if (snap.Phase == "Settle")
        {
            // 一轮结束：把线索记进历史，然后等下一轮
            var key = $"settle:{snap.Round}";
            if (_lastActionKey != key)
            {
                _lastActionKey = key;
                var line = JmzPromptBuilder.FormatHistoryLine(snap);
                if (!_history.Contains(line))
                {
                    _history.Add(line);
                    await _log($"[{_options.Nickname}] 记录线索：{line}");
                }
            }
            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }

        await Task.Delay(_options.PollIntervalMs, ct);
        return false;
    }

    // ---------------------------------------------------------------- 房主

    private async Task<bool> OwnerSetupAsync(JmzSnapshot snap, CancellationToken ct)
    {
        var occupied = snap.Seats.Count(s => s.Occupied);

        // 人数：设一次就记住，绝不回改。
        // （之前卡坦岛/牛头王吃过亏：每轮覆盖导致用户改不动）
        if (!_playerCountApplied && _options.PlayerCount >= 4)
        {
            var raw = await _exec(JmzScripts.ConfigurePlayers(_options.PlayerCount), ct);
            _playerCountApplied = true;
            await _log($"[{_options.Nickname}] 人数设为 {_options.PlayerCount}: {ResultText(raw)}");
            await Task.Delay(_options.ActionDelayMs, ct);
            return true;
        }

        // 至少 4 人才开局
        if (occupied >= 4)
        {
            var raw = await _exec(JmzScripts.StartGame(), ct);
            await _log($"[{_options.Nickname}] 开始游戏: {ResultText(raw)}");
            if (IsOk(raw))
            {
                await Task.Delay(2500, ct);
                return true;
            }
        }

        await Task.Delay(_options.PollIntervalMs, ct);
        return false;
    }

    // ---------------------------------------------------------------- 写线索

    private async Task<bool> WriteCluesAsync(JmzSnapshot snap, CancellationToken ct)
    {
        // 只有加密员能提交
        if (!snap.IsEncryptor)
        {
            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }

        if (!snap.AvailableActions.Contains("SubmitClues"))
        {
            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }

        // 防重复：同一轮只提交一次
        var key = $"clues:{snap.Round}";
        if (_lastActionKey == key)
        {
            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }

        var clues = await DecideCluesAsync(snap, ct);
        if (clues == null || clues.Count != 3)
        {
            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }

        var raw = await _exec(JmzScripts.SubmitClues(clues), ct);
        await _log($"[{_options.Nickname}] 提交线索 [{string.Join(" / ", clues)}]: {ResultText(raw)}");

        if (IsOk(raw))
        {
            _lastActionKey = key;
            _usedClues.AddRange(clues);
        }

        await Task.Delay(_options.ActionDelayMs, ct);
        return true;
    }

    /// <summary>决定三条线索。</summary>
    private async Task<List<string>?> DecideCluesAsync(JmzSnapshot snap, CancellationToken ct)
    {
        // 截码战**不支持本地算法**：这游戏本质是语言联想，
        // 本地算法只能给「关键词前两个字」这种废线索，
        // 结果是队友解不出、自己误传两次直接输掉。
        // 宁可报错让人换模型，也不要给一个假装能玩的假 AI。
        if (_ai == null || LocalBrain.IsLocal(_options.Model))
        {
            await _log($"[{_options.Nickname}] ⚠ 截码战需要大模型：当前是本地算法，无法给出有效线索。" +
                       $"请到「设置」把该 AI 的模型换成任一在线模型。");
            return null;
        }

        var sys = JmzPromptBuilder.SystemPrompt;
        var user = JmzPromptBuilder.BuildUserPrompt(snap, _history);

        try
        {
            var reply = await _ai.ChatAsync(_options.Model, sys, user, ct, "写线索");
            return ParseClues(reply.Content, snap);
        }
        catch (Exception ex)
        {
            // 模型失败也不退回本地算法——本地线索等于送分。
            // 直接放弃本轮提交（超时后本队会判误传，但至少不是错误答案）。
            await _log($"[{_options.Nickname}] 模型调用失败：{ex.Message}（截码战不降级到本地算法）");
            return null;
        }
    }

    /// <summary>解析模型返回的线索。</summary>
    private List<string>? ParseClues(string? json, JmzSnapshot snap)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("clues", out var arr)) return null;
            if (arr.ValueKind != JsonValueKind.Array) return null;

            var list = new List<string>();
            foreach (var e in arr.EnumerateArray())
            {
                var s = e.GetString()?.Trim();
                if (!string.IsNullOrEmpty(s)) list.Add(s);
            }

            if (list.Count != 3) return null;

            // 校验：不能直接是关键词本身
            for (var i = 0; i < 3; i++)
            {
                var target = snap.WordOf(snap.Code.Count > i ? snap.Code[i] : 0);
                if (!string.IsNullOrEmpty(target) && list[i] == target)
                    list[i] = "相关";   // 太直白，兜底替换
            }

            return list;
        }
        catch { return null; }
    }

    // ---------------------------------------------------------------- 解码

    private async Task<bool> DecodeAsync(JmzSnapshot snap, CancellationToken ct)
    {
        if (!snap.IsDecoder)
        {
            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }

        if (!snap.AvailableActions.Contains("SubmitCode"))
        {
            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }

        var key = $"code:{snap.Round}";
        if (_lastActionKey == key)
        {
            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }

        var code = await DecideCodeAsync(snap, ct);
        if (code == null || code.Count != 3)
        {
            await Task.Delay(_options.PollIntervalMs, ct);
            return false;
        }

        var raw = await _exec(JmzScripts.SubmitCode(code), ct);
        await _log($"[{_options.Nickname}] 提交密码 {string.Join("-", code)}: {ResultText(raw)}");

        if (IsOk(raw))
        {
            _lastActionKey = key;

            // 本轮线索记进历史（解码阶段双方线索都已公开）
            var line = JmzPromptBuilder.FormatHistoryLine(snap);
            if (!string.IsNullOrEmpty(line) && !_history.Contains(line))
            {
                _history.Add(line);
                await _log($"[{_options.Nickname}] 记录线索：{line}");
            }
        }

        await Task.Delay(_options.ActionDelayMs, ct);
        return true;
    }

    /// <summary>决定要提交的密码。</summary>
    private async Task<List<int>?> DecideCodeAsync(JmzSnapshot snap, CancellationToken ct)
    {
        // 同上：解码也要靠语义联想，本地算法做不了。
        if (_ai == null || LocalBrain.IsLocal(_options.Model))
        {
            await _log($"[{_options.Nickname}] ⚠ 截码战需要大模型：本地算法无法解码。");
            return null;
        }

        var sys = JmzPromptBuilder.SystemPrompt;
        var user = JmzPromptBuilder.BuildUserPrompt(snap, _history);

        try
        {
            var reply = await _ai.ChatAsync(_options.Model, sys, user, ct, "解码");
            return ParseCode(reply.Content);
        }
        catch (Exception ex)
        {
            await _log($"[{_options.Nickname}] 模型调用失败：{ex.Message}（截码战不降级到本地算法）");
            return null;
        }
    }

    private static List<int>? ParseCode(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("code", out var arr)) return null;
            if (arr.ValueKind != JsonValueKind.Array) return null;

            var list = new List<int>();
            foreach (var e in arr.EnumerateArray())
            {
                if (!e.TryGetInt32(out var n)) return null;
                if (n < 1 || n > 4) return null;
                list.Add(n);
            }

            if (list.Count != 3) return null;
            if (list.Distinct().Count() != 3) return null;   // 密码不会重复
            return list;
        }
        catch { return null; }
    }

    // ---------------------------------------------------------------- 探测

    private async Task<JmzSnapshot?> ProbeAsync(CancellationToken ct)
    {
        try
        {
            var raw = await _exec(JmzProbe.ProbeScript, ct);
            if (string.IsNullOrWhiteSpace(raw)) return null;

            // exec 可能返回 {result:...} 包装，取最外层 JSON
            var json = ExtractJson(raw);
            if (json == null) return null;

            var dto = JsonSerializer.Deserialize<JmzProbeDto>(json, JsonOpts);
            return dto?.ToSnapshot();
        }
        catch { return null; }
    }

    private static string? ExtractJson(string raw)
    {
        var s = raw.Trim();
        if (s.StartsWith('{')) return s;

        // 有些执行器返回 {"ok":true,"result":"<json 字符串>"}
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
}

/// <summary>探测脚本返回的原始 DTO（字段名与 JmzProbe.js 输出一致）。</summary>
internal sealed class JmzProbeDto
{
    public string Phase { get; set; } = "Unknown";
    public string Step { get; set; } = string.Empty;
    public string RoomId { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public int Round { get; set; }
    public int MaxRound { get; set; }
    public string MyTeam { get; set; } = string.Empty;
    public int MySeat { get; set; }
    public string MyRole { get; set; } = string.Empty;
    public List<JmzSeat> Seats { get; set; } = new();
    public List<JmzKeyword> Keywords { get; set; } = new();
    public List<int> Code { get; set; } = new();
    public List<JmzClueInput> ClueInputs { get; set; } = new();
    public JmzClues Clues { get; set; } = new();
    public JmzScore Score { get; set; } = new();
    public List<string> AvailableActions { get; set; } = new();
    public List<string> Buttons { get; set; } = new();
    public string StatusText { get; set; } = string.Empty;

    public JmzSnapshot ToSnapshot() => new()
    {
        Phase = Phase,
        Step = Step,
        RoomId = RoomId,
        Url = Url,
        Round = Round,
        MaxRound = MaxRound,
        MyTeam = MyTeam,
        MySeat = MySeat,
        MyRole = MyRole,
        IsOwner = Seats.Any(s => s.IsMe && s.IsOwner),
        Seats = Seats,
        Keywords = Keywords,
        Code = Code,
        ClueInputs = ClueInputs,
        Clues = Clues,
        Score = Score,
        AvailableActions = AvailableActions,
        Buttons = Buttons,
        StatusText = StatusText
    };
}
