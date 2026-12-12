namespace RailwayTour.Core.Engine;

/// <summary>
/// 一个座位的自动驾驶。铁路和卡坦岛各有实现，
/// UI 只依赖这个接口，所以两套游戏可以共用同一套循环和窗口管理。
/// </summary>
public interface IGameBot
{
    /// <summary>昵称（显示在卡片上）。</summary>
    string Nickname { get; }

    /// <summary>是否正在忙（UI 可用来显示「思考中」）。</summary>
    bool IsBusy { get; }

    /// <summary>是否已停止。</summary>
    bool Stopped { get; }

    /// <summary>
    /// 与具体游戏无关的状态摘要（座位 / 阶段 / 是否轮到我）。
    /// 铁路用 GameSnapshot，卡坦岛用 CatanSnapshot，各自投影成这个。
    /// </summary>
    BotStatus? LastStatus { get; }

    /// <summary>推进一小步：读页面 → 决策 → 执行。UI 循环反复调用。</summary>
    Task<bool> TickAsync(CancellationToken ct);

    /// <summary>停止（幂等）。</summary>
    void Stop();

    /// <summary>把回放落盘（幂等）。</summary>
    void SaveReplay();
}

/// <summary>与具体游戏无关的状态摘要，给 UI 用。</summary>
public sealed class BotStatus
{
    public int MySeat { get; init; }
    public string PhaseText { get; init; } = string.Empty;
    public bool IsMyTurn { get; init; }
    public int Score { get; init; }
    public int OccupiedSeats { get; init; }
    public bool IsOwner { get; init; }
    public bool Finished { get; init; }

    public override string ToString() =>
        $"座位{MySeat} {PhaseText}{(IsMyTurn ? " 我的回合" : "")}";
}
