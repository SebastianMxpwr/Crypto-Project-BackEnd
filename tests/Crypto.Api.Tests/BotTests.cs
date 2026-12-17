using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Crypto.Backtest;
using Crypto.Core;
using Crypto.MarketData;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Crypto.Api.Tests;

public class BotTests
{
    class FakeFeedFactory(Func<ILiveFeed> make) : IBotFeedFactory
    {
        public ILiveFeed Create(BotStartRequest r, CoinConfig c, TimeSpan span, int seed) => make();
    }

    class FakeFeed(IEnumerable<Candle> candles, int warmup) : ILiveFeed
    {
        public int WarmupCount => warmup;
        public Action<string?>? OnError { get; set; }
        public async IAsyncEnumerable<Candle> StreamAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            foreach (var c in candles) { yield return c; await Task.Delay(1, ct); }
        }
    }

    class Handler(HttpStatusCode code) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(new HttpResponseMessage(code));
    }

    static WebApplicationFactory<Program> NewFactory(Action<IServiceCollection>? services = null, params (string, string)[] settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("CoinGecko:Enabled", "false");
            b.UseSetting("MarketData:DbPath", Path.Combine(Path.GetTempPath(), $"cp-{Guid.NewGuid():N}.db"));
            foreach (var (k, v) in settings) b.UseSetting(k, v);
            if (services is not null) b.ConfigureTestServices(services);
        });

    static StringContent Body(object o) => new(JsonSerializer.Serialize(o), Encoding.UTF8, "application/json");

    static object Start(string mode = "demo", string coin = "bitcoin", string interval = "1m", int fast = 20, int slow = 50) =>
        new { mode, coinId = coin, interval, strategy = "sma-cross", @params = new { fast, slow }, regimeFilter = false, initialCash = 10000 };

    static async Task<JsonElement> Json(HttpResponseMessage r) => JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.Clone();

    static async Task<JsonElement> Snapshot(HttpClient http) => await Json(await http.GetAsync("/api/bot/snapshot"));

    static async Task<JsonElement> WaitSnapshot(HttpClient http, Func<JsonElement, bool> ok)
    {
        for (int i = 0; i < 500; i++)
        {
            var s = await Snapshot(http);
            if (ok(s.GetProperty("status"))) return s;
            await Task.Delay(20);
        }
        throw new TimeoutException("El bot no llegó al estado esperado");
    }

    [Fact]
    public async Task Start_stop_and_conflict()
    {
        await using var f = NewFactory(null, ("Bot:DemoCandleMs", "5"));
        var http = f.CreateClient();

        var r1 = await http.PostAsync("/api/bot/start", Body(Start()));
        var r2 = await http.PostAsync("/api/bot/start", Body(Start()));
        await WaitSnapshot(http, s => s.GetProperty("candlesProcessed").GetInt32() >= 3);
        var stop = await http.PostAsync("/api/bot/stop", null);

        Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
        var st = await Json(r1);
        Assert.Equal(("running", "demo", "bitcoin", "BTCUSDT"), (st.GetProperty("state").GetString(), st.GetProperty("mode").GetString(),
            st.GetProperty("coinId").GetString(), st.GetProperty("symbol").GetString()));
        Assert.True(st.GetProperty("seed").GetInt32() > 0);
        Assert.Equal(HttpStatusCode.Conflict, r2.StatusCode);
        Assert.Equal("El bot ya está corriendo", (await Json(r2)).GetProperty("error").GetString());
        var done = await Json(stop);
        Assert.Equal("stopped", done.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, done.GetProperty("position").ValueKind);
    }

    [Theory]
    [InlineData("demo", "bitcoin", "1m", 50, 20)]
    [InlineData("demo", "dogecoin", "1m", 20, 50)]
    [InlineData("demo", "bitcoin", "4h", 20, 50)]
    [InlineData("real", "bitcoin", "1m", 20, 50)]
    public async Task Start_validation_returns_400_with_spanish_message(string mode, string coin, string interval, int fast, int slow)
    {
        await using var f = NewFactory();

        var r = await f.CreateClient().PostAsync("/api/bot/start", Body(Start(mode, coin, interval, fast, slow)));

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace((await Json(r)).GetProperty("error").GetString()));
    }

    [Fact]
    public async Task Kill_switch_stops_the_loop_and_sets_state_killed()
    {
        var t0 = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        double[] closes = [.. Enumerable.Repeat(100.0, 20), 99, 98, 97, 100, 104, 108, 40, 40, 40, 40, 40, 40, 40, 40, 40, 40];
        var candles = closes.Select((c, i) =>
        {
            double open = i == 0 ? c : closes[i - 1];
            if (i == 26) open = 40; // gap down while long
            return new Candle(t0.AddMinutes(i), open, Math.Max(open, c) + 0.5, Math.Min(open, c) - 0.5, c, 1);
        }).ToList();
        await using var f = NewFactory(s => s.AddSingleton<IBotFeedFactory>(new FakeFeedFactory(() => new FakeFeed(candles, 20))));
        var http = f.CreateClient();

        await http.PostAsync("/api/bot/start", Body(Start(fast: 2, slow: 3)));
        var snap = await WaitSnapshot(http, s => s.GetProperty("state").GetString() != "running");
        await Task.Delay(100); // if the loop kept going, candlesProcessed would grow
        var later = await Snapshot(http);

        var st = snap.GetProperty("status");
        Assert.Equal("killed", st.GetProperty("state").GetString());
        Assert.True(st.GetProperty("metrics").GetProperty("killSwitchTriggered").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, st.GetProperty("killSwitchAt").ValueKind);
        Assert.Equal(st.GetProperty("candlesProcessed").GetInt32(), later.GetProperty("status").GetProperty("candlesProcessed").GetInt32());
        Assert.True(st.GetProperty("candlesProcessed").GetInt32() < closes.Length - 3);
        Assert.Equal("stop", snap.GetProperty("trades")[0].GetProperty("reason").GetString()); // the gap hit the stop first; the kill switch still tripped
    }

    [Fact]
    public async Task Snapshot_follows_contract_and_caps_buffers_at_500()
    {
        await using var f = NewFactory(null, ("Bot:DemoCandleMs", "1"));
        var http = f.CreateClient();

        await http.PostAsync("/api/bot/start", Body(Start()));
        var snap = await WaitSnapshot(http, s => s.GetProperty("candlesProcessed").GetInt32() >= 520);
        await http.PostAsync("/api/bot/stop", null);

        Assert.Equal(["status", "candles", "equity", "trades"], snap.EnumerateObject().Select(p => p.Name));
        Assert.Equal(["state", "mode", "coinId", "symbol", "interval", "strategy", "strategyName", "params", "regimeFilter", "seed", "startedAt", "initialCash", "equity", "cash",
            "position", "dayStartEquity", "maxDailyLossPct", "killSwitchAt", "metrics", "candlesProcessed", "lastCandleTime", "error"],
            snap.GetProperty("status").EnumerateObject().Select(p => p.Name));
        Assert.Equal(["totalReturnPct", "buyHoldReturnPct", "maxDrawdownPct", "sharpe", "winRatePct", "profitFactor", "trades", "feesPaid",
            "killSwitchTriggered"], snap.GetProperty("status").GetProperty("metrics").EnumerateObject().Select(p => p.Name));
        Assert.Equal(["time", "open", "high", "low", "close", "volume"], snap.GetProperty("candles")[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(["time", "equity"], snap.GetProperty("equity")[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(500, snap.GetProperty("candles").GetArrayLength());
        Assert.Equal(500, snap.GetProperty("equity").GetArrayLength());
    }

    [Fact]
    public async Task Online_feed_failure_goes_to_status_error_and_bot_keeps_running()
    {
        await using var f = NewFactory(
            s => s.AddSingleton(new BinanceKlinesClient(new HttpClient(new Handler(HttpStatusCode.ServiceUnavailable)), pause: TimeSpan.Zero)),
            ("Bot:OnlinePollSeconds", "0.01"));
        var http = f.CreateClient();

        await http.PostAsync("/api/bot/start", Body(Start("online")));
        var snap = await WaitSnapshot(http, s => s.GetProperty("error").ValueKind == JsonValueKind.String);
        var stop = await Json(await http.PostAsync("/api/bot/stop", null));

        var st = snap.GetProperty("status");
        Assert.Equal("running", st.GetProperty("state").GetString());
        Assert.Contains("Binance", st.GetProperty("error").GetString());
        Assert.Equal(JsonValueKind.Null, st.GetProperty("seed").ValueKind);
        Assert.Equal("stopped", stop.GetProperty("state").GetString());
    }

    [Fact]
    public async Task Backtest_synthetic_matches_engine_and_curve_is_at_most_1000_points()
    {
        await using var f = NewFactory();
        var http = f.CreateClient();
        var expected = BacktestEngine.Run(new SyntheticFeed(42).Generate(5000), new SmaCrossStrategy(20, 50), new RiskSettings(), new SimulatedBroker(),
            candlesPerYear: Intervals.CandlesPerYear("1h"));

        var res = await http.PostAsync("/api/backtest/run", Body(new { source = "synthetic", coinId = "bitcoin", interval = "1h", strategy = "sma-cross", @params = new { fast = 20, slow = 50 }, regimeFilter = false, initialCash = 10000 }));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var j = await Json(res);
        Assert.Equal(expected.Metrics, j.GetProperty("metrics").Deserialize<Metrics>(new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Equal(5000, j.GetProperty("candlesCount").GetInt32());
        var eq = j.GetProperty("equity");
        Assert.InRange(eq.GetArrayLength(), 2, 1000);
        Assert.Equal(expected.Equity[^1], eq[eq.GetArrayLength() - 1].GetProperty("equity").GetDouble());
        Assert.Equal(expected.Trades.Count, j.GetProperty("trades").GetArrayLength());
    }

    [Theory]
    [InlineData("""{"coinId":"bitcoin","interval":"1h","train":4320,"test":720,"initialCash":10000}""")] // sin velas
    [InlineData("""{"coinId":"bitcoin","interval":"1h","train":100,"test":720,"initialCash":10000}""")]  // train < 150
    [InlineData("""{"coinId":"bitcoin","interval":"1h","train":4320,"test":0,"initialCash":10000}""")]   // test = 0
    public async Task Walkforward_invalid_or_insufficient_candles_returns_400(string body)
    {
        await using var f = NewFactory(s => s.AddSingleton(new BinanceKlinesClient(new HttpClient(new Handler(HttpStatusCode.ServiceUnavailable)), pause: TimeSpan.Zero)));

        var res = await f.CreateClient().PostAsync("/api/backtest/walkforward", new StringContent(body, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace((await Json(res)).GetProperty("error").GetString()));
    }
}
