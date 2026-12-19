using System.Net;
using System.Text;
using System.Text.Json;
using RailwayTour.Core.Ai;
using RailwayTour.Core.Engine;
using RailwayTour.Core.Models;
using RailwayTour.Core.Settings;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 拉密在线模型的端到端测试。
///
/// 用本地假服务模拟 OpenAI 兼容接口，验证整条链路：
///   LmBot → AiClient → HTTP → 解析 → 规则校验 → 出牌方案
///
/// 这块的背景：LmBot 里 _ai 原本只赋值、从不调用，
/// 选了在线模型实际跑的还是本地算法。
/// </summary>
public class LmLlmEndToEndTests
{
    [Fact]
    public async Task UsesLlmPlanWhenModelGivesValidGroups()
    {
        // 模型给出一个合法的顺组
        var server = new FakeLlmServer(_ =>
            """{"action":"PlaceTiles","groups":[[{"num":3,"color":"red"},{"num":4,"color":"red"},{"num":5,"color":"red"}]],"reasoning":"顺组"}""");

        try
        {
            var logs = new List<string>();
            var bot = NewBot(server.Endpoint, logs);

            // 通过反射调用私有方法，直接验证 LLM 决策这一段
            var snap = new LmSnapshot { RoomId = "t", Phase = "Playing", MyTurn = true, HasBrokenIce = true };
            snap.Hand.AddRange(new[]
            {
                N(3, LmColor.Red), N(4, LmColor.Red), N(5, LmColor.Red),
                N(9, LmColor.Blue), N(11, LmColor.Blue)
            });

            var plan = await InvokeTryLlm(bot, snap);

            Assert.NotNull(plan);
            Assert.Single(plan!);
            Assert.Equal(3, plan[0].Tiles.Count);
            Assert.Equal(1, server.CallCount);
        }
        finally
        {
            server.Dispose();
        }
    }

    [Fact]
    public async Task RejectsPlanUsingTilesNotInHand()
    {
        // 模型用了手里没有的牌 → 必须拒绝，退回本地算法
        var server = new FakeLlmServer(_ =>
            """{"action":"PlaceTiles","groups":[[{"num":11,"color":"black"},{"num":12,"color":"black"},{"num":13,"color":"black"}]]}""");

        try
        {
            var logs = new List<string>();
            var bot = NewBot(server.Endpoint, logs);

            var snap = new LmSnapshot { RoomId = "t", Phase = "Playing", MyTurn = true, HasBrokenIce = true };
            snap.Hand.AddRange(new[] { N(3, LmColor.Red), N(4, LmColor.Red), N(5, LmColor.Red) });

            var plan = await InvokeTryLlm(bot, snap);

            Assert.Null(plan);
            Assert.Contains(logs, s => s.Contains("不在手里"));
        }
        finally
        {
            server.Dispose();
        }
    }

    [Fact]
    public async Task RejectsIllegalGroupFromModel()
    {
        // 模型给了不连续的「顺组」→ 必须拒绝
        var server = new FakeLlmServer(_ =>
            """{"action":"PlaceTiles","groups":[[{"num":3,"color":"red"},{"num":5,"color":"red"},{"num":7,"color":"red"}]]}""");

        try
        {
            var logs = new List<string>();
            var bot = NewBot(server.Endpoint, logs);

            var snap = new LmSnapshot { RoomId = "t", Phase = "Playing", MyTurn = true, HasBrokenIce = true };
            snap.Hand.AddRange(new[] { N(3, LmColor.Red), N(5, LmColor.Red), N(7, LmColor.Red) });

            var plan = await InvokeTryLlm(bot, snap);

            Assert.Null(plan);
            Assert.Contains(logs, s => s.Contains("不合法"));
        }
        finally
        {
            server.Dispose();
        }
    }

    [Fact]
    public async Task RejectsPlanBelowBreakIceThreshold()
    {
        // 未破冰，模型给的小组合只有 12 分 → 必须拒绝
        var server = new FakeLlmServer(_ =>
            """{"action":"PlaceTiles","groups":[[{"num":3,"color":"red"},{"num":4,"color":"red"},{"num":5,"color":"red"}]]}""");

        try
        {
            var logs = new List<string>();
            var bot = NewBot(server.Endpoint, logs);

            var snap = new LmSnapshot { RoomId = "t", Phase = "Playing", MyTurn = true, HasBrokenIce = false };
            snap.Hand.AddRange(new[] { N(3, LmColor.Red), N(4, LmColor.Red), N(5, LmColor.Red) });

            var plan = await InvokeTryLlm(bot, snap);

            Assert.Null(plan);
            Assert.Contains(logs, s => s.Contains("破冰"));
        }
        finally
        {
            server.Dispose();
        }
    }

    [Fact]
    public async Task ReturnsEmptyPlanWhenModelSaysDraw()
    {
        var server = new FakeLlmServer(_ => """{"action":"DrawTile","reasoning":"凑不出"}""");

        try
        {
            var logs = new List<string>();
            var bot = NewBot(server.Endpoint, logs);

            var snap = new LmSnapshot { RoomId = "t", Phase = "Playing", MyTurn = true, HasBrokenIce = true };
            snap.Hand.AddRange(new[] { N(3, LmColor.Red) });

            var plan = await InvokeTryLlm(bot, snap);

            Assert.NotNull(plan);
            Assert.Empty(plan!);
        }
        finally
        {
            server.Dispose();
        }
    }

    [Fact]
    public async Task ReturnsNullWhenServerErrors()
    {
        // 服务端 500 → 退回本地算法，不能抛异常让 Bot 卡死
        var server = new FakeLlmServer(_ => null, status: HttpStatusCode.InternalServerError);

        try
        {
            var logs = new List<string>();
            var bot = NewBot(server.Endpoint, logs);

            var snap = new LmSnapshot { RoomId = "t", Phase = "Playing", MyTurn = true, HasBrokenIce = true };
            snap.Hand.AddRange(new[] { N(3, LmColor.Red) });

            var plan = await InvokeTryLlm(bot, snap);

            Assert.Null(plan);
            Assert.Contains(logs, s => s.Contains("失败") || s.Contains("改用本地算法"));
        }
        finally
        {
            server.Dispose();
        }
    }

    // ---------- 辅助 ----------

    private static LmBot NewBot(ApiEndpoint endpoint, List<string> logs)
    {
        var options = new LmBotOptions
        {
            RoomId = "t",
            Model = endpoint,
            Nickname = "AI",
            ActionDelayMs = 1,
            PollIntervalMs = 1
        };

        return new LmBot(
            options,
            (script, ct) => Task.FromResult("""{"ok":true}"""),
            s => { lock (logs) logs.Add(s); return Task.CompletedTask; },
            ai: new AiClient(null));
    }

    /// <summary>反射调用私有的 TryLlmPlanAsync。</summary>
    private static async Task<List<LmPlayGroup>?> InvokeTryLlm(LmBot bot, LmSnapshot snap)
    {
        var mi = typeof(LmBot).GetMethod("TryLlmPlanAsync",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

        Assert.NotNull(mi);

        var task = (Task<List<LmPlayGroup>?>)mi!.Invoke(bot, new object[] { snap, CancellationToken.None })!;
        return await task;
    }

    private static LmTile N(int num, LmColor color) => new()
    {
        Num = num,
        Color = color,
        Label = num.ToString(),
        WildKind = LmWildKind.None
    };

    /// <summary>极简的 OpenAI 兼容假服务。</summary>
    private sealed class FakeLlmServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _cts = new();
        private readonly Func<string, string?> _reply;
        private readonly HttpStatusCode _status;
        private int _calls;

        public ApiEndpoint Endpoint { get; }
        public int CallCount => _calls;

        public FakeLlmServer(Func<string, string?> reply, HttpStatusCode status = HttpStatusCode.OK)
        {
            _reply = reply;
            _status = status;

            var port = FreePort();
            var prefix = $"http://127.0.0.1:{port}/";
            _listener.Prefixes.Add(prefix);
            _listener.Start();

            Endpoint = new ApiEndpoint
            {
                Id = "fake",
                Name = "假模型",
                BaseUrl = prefix.TrimEnd('/'),
                Model = "fake-model",
                ApiKey = "test",
                TimeoutSeconds = 15
            };

            _ = Task.Run(LoopAsync);
        }

        private async Task LoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync(); }
                catch { return; }

                _ = Task.Run(() => HandleAsync(ctx));
            }
        }

        private async Task HandleAsync(HttpListenerContext ctx)
        {
            Interlocked.Increment(ref _calls);

            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            await reader.ReadToEndAsync();

            if (_status != HttpStatusCode.OK)
            {
                ctx.Response.StatusCode = (int)_status;
                ctx.Response.Close();
                return;
            }

            var content = _reply("") ?? "";

            var body = JsonSerializer.Serialize(new
            {
                choices = new[] { new { message = new { role = "assistant", content } } }
            });

            var bytes = Encoding.UTF8.GetBytes(body);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/json";
            ctx.Response.ContentLength64 = bytes.Length;
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        }

        private static int FreePort()
        {
            var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            l.Start();
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            _listener.Close();
        }
    }
}
