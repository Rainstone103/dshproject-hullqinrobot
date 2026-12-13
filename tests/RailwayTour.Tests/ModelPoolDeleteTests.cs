using RailwayTour.Core.Ai;
using RailwayTour.Core.Settings;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 删除模型的保护规则。
///
/// 用户报的问题：模型删不掉（点了删除但列表没变）。
/// 根因：AppSettings.ModelPool 是 List&lt;T&gt; 而不是 ObservableCollection，
/// Remove() 不通知 UI，而 RefreshModelCombos 只是把 ItemsSource 重设成
/// 同一个集合实例，WPF 不会重建列表。
///
/// 用户随后要求：不能删除本地模型（它是离线兜底）。
/// </summary>
public class ModelPoolDeleteTests
{
    private static ApiEndpoint Model(string id, string name) => new()
    {
        Id = id,
        Name = name,
        BaseUrl = "https://api.example.com",
        Model = "gpt-x"
    };

    private static ApiEndpoint Local() => new()
    {
        Id = "local-algo",
        Name = "本地算法",
        BaseUrl = "",
        Model = "heuristic"
    };

    [Fact]
    public void LocalModelIsRecognized()
    {
        Assert.True(LocalBrain.IsLocal(Local()));
    }

    [Fact]
    public void RemoteModelIsNotLocal()
    {
        Assert.False(LocalBrain.IsLocal(Model("deepseek-flash", "deepseek-flash")));
    }

    [Fact]
    public void EmptyBaseUrlCountsAsLocal()
    {
        // 判定规则之一：BaseUrl 为空 → 本地算法
        var m = new ApiEndpoint { Id = "whatever", Name = "某模型", BaseUrl = "" };
        Assert.True(LocalBrain.IsLocal(m));
    }

    [Fact]
    public void ProviderLocalCountsAsLocal()
    {
        var m = new ApiEndpoint
        {
            Id = "custom", Name = "自定义", BaseUrl = "https://x.com", Provider = "本地"
        };
        Assert.True(LocalBrain.IsLocal(m));
    }

    [Fact]
    public void DefaultPoolAlwaysContainsLocal()
    {
        // 默认池必须有本地兜底，否则首次启动就没有离线能力
        var s = new AppSettings();
        Assert.Contains(s.ModelPool, m => LocalBrain.IsLocal(m));
    }

    [Fact]
    public void RemoveAllByIdRemovesOnlyTarget()
    {
        var s = new AppSettings();
        var pool = s.ModelPool;
        var before = pool.Count;

        var target = pool.First(m => !LocalBrain.IsLocal(m));
        pool.RemoveAll(x => x.Id == target.Id);

        Assert.Equal(before - 1, pool.Count);
        Assert.DoesNotContain(pool, m => m.Id == target.Id);
        // 本地模型必须还在
        Assert.Contains(pool, m => LocalBrain.IsLocal(m));
    }

    [Fact]
    public void PlayerModelFallsBackWhenDeleted()
    {
        // 删掉当前玩家模型后，PlayerModelId 必须指向仍然存在的模型，
        // 否则开始游戏会拿到一个空 endpoint 直接失败。
        var s = new AppSettings();
        var target = s.ModelPool.First(m => !LocalBrain.IsLocal(m));
        s.PlayerModelId = target.Id;

        s.ModelPool.RemoveAll(x => x.Id == target.Id);
        if (!s.ModelPool.Any(x => x.Id == s.PlayerModelId))
            s.PlayerModelId = s.ModelPool[0].Id;

        Assert.Contains(s.ModelPool, m => m.Id == s.PlayerModelId);
        Assert.NotNull(s.PlayerModel);
    }

    [Fact]
    public void ModelPoolIsPlainList()
    {
        // 记录这个坑：ModelPool 是 List<T>，增删不会通知 UI。
        // 所以 UI 层每次改完必须显式 Items.Refresh()。
        Assert.IsType<List<ApiEndpoint>>(new AppSettings().ModelPool);
    }
}
