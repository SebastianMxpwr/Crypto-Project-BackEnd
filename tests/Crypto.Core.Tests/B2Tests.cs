using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Crypto.Backtest;
using Crypto.Core;
using Crypto.MarketData;

namespace Crypto.Core.Tests;

internal sealed class FakeKlines(Func<long, string> page) : HttpMessageHandler
{
    public List<long> StartTimes { get; } = [];
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        long start = long.Parse(Regex.Match(req.RequestUri!.Query, @"startTime=(\d+)").Groups[1].Value);
        StartTimes.Add(start);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(page(start), Encoding.UTF8, "application/json") });
    }
}

public class MarketDataTests
{
    private const long Hour = 3_600_000, T0 = 1_640_995_200_000; // 2022-01-01
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeMilliseconds(T0 + 1100 * Hour + Hour / 2);

    private static string Page(long firstIdx, int n) => "[" + string.Join(",", Enumerable.Range((int)firstIdx, n).Select(i =>
        $"[{T0 + i * Hour},\"{i + 1}.5\",\"{i + 2}\",\"{i}\",\"{i + 1}\",\"10\",{T0 + (i + 1) * Hour - 1},\"0\",1,\"0\",\"0\",\"0\"]")) + "]";

    // 1100 closed candles (idx 0..1099) and candle 1100 still open at Now.
    private static string Serve(long start)
    {
        long first = (start - T0 + Hour - 1) / Hour;
        return Page(first, (int)Math.Min(1000, 1101 - first));
    }

    private static BinanceKlinesClient Client(FakeKlines h) => new(new HttpClient(h), () => Now, TimeSpan.Zero);

    [Fact]
    public void Parse_MapsFields_AndDropsOpenCandle()
    {
        var (c, open) = BinanceKlinesClient.Parse(Page(0, 2), T0 + Hour + 5); // second candle closes at T0+2h-1 > now
        var k = Assert.Single(c);
        Assert.True(open);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(T0), k.Time);
        Assert.Equal((1.5, 2, 0, 1, 10), (k.Open, k.High, k.Low, k.Close, k.Volume));
    }

    [Fact]
    public async Task Pagination_TwoPages_NoDuplicates_NoOpenCandle()
    {
        var h = new FakeKlines(Serve);
        var c = await Client(h).GetKlinesAsync("BTCUSDT", "1h", DateTimeOffset.FromUnixTimeMilliseconds(T0));
        Assert.Equal(2, h.StartTimes.Count);
        Assert.Equal(1100, c.Count);
        Assert.Equal(1100, c.Select(x => x.Time).Distinct().Count());
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(T0 + 1099 * Hour), c[^1].Time);
    }

    [Fact]
    public async Task Store_RoundTrip_NoDuplicates_IncrementalSync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cp-{Guid.NewGuid():N}.db");
        try
        {
            var store = new HistoricalStore(path);
            var h = new FakeKlines(Serve);
            var from = DateTimeOffset.FromUnixTimeMilliseconds(T0);
            Assert.Equal(1100, await store.SyncAsync(Client(h), "BTCUSDT", "1h", from));

            var expected = await Client(new FakeKlines(Serve)).GetKlinesAsync("BTCUSDT", "1h", from);
            Assert.Equal(expected, store.Load("BTCUSDT", "1h"));

            store.Save("BTCUSDT", "1h", expected); // reinserting does not duplicate
            Assert.Equal(1100, store.Stats("BTCUSDT", "1h").Count);

            var h2 = new FakeKlines(Serve);
            Assert.Equal(0, await store.SyncAsync(Client(h2), "BTCUSDT", "1h", from));
            Assert.Equal(T0 + 1099 * Hour + 1, h2.StartTimes[0]); // resumes right after the last stored candle
            Assert.Equal(10, store.Load("BTCUSDT", "1h", from, from.AddHours(9)).Count);
        }
        finally { foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) try { File.Delete(f); } catch { } }
    }

    [Fact]
    public async Task Sync_BackfillsWhenFromIsBeforeFirstStoredCandle()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cp-{Guid.NewGuid():N}.db");
        try
        {
            var store = new HistoricalStore(path);
            var from = DateTimeOffset.FromUnixTimeMilliseconds(T0);
            Assert.Equal(600, await store.SyncAsync(Client(new FakeKlines(Serve)), "BTCUSDT", "1h", from.AddHours(500)));

            var h = new FakeKlines(Serve);
            Assert.Equal(500, await store.SyncAsync(Client(h), "BTCUSDT", "1h", from));
            Assert.Equal(T0, h.StartTimes[0]); // backfill starts at the requested `from`
            Assert.Equal(from, store.Load("BTCUSDT", "1h")[0].Time);
            Assert.Equal(1100, store.Stats("BTCUSDT", "1h").Count);
        }
        finally { foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) try { File.Delete(f); } catch { } }
    }
}

public class WalkForwardTests
{
    private sealed class Scripted(Func<int, Signal> f) : IStrategy
    {
        public string Name => "scripted";
        public Signal OnCandle(IReadOnlyList<Candle> h) => f(h.Count - 1);
    }

    private sealed class Spy : IStrategy
    {
        public DateTimeOffset MaxSeen;
        public string Name => "spy";
        public Signal OnCandle(IReadOnlyList<Candle> h)
        {
            if (h[^1].Time > MaxSeen) MaxSeen = h[^1].Time;
            return h.Count % 4 == 0 ? Signal.EnterLong : h.Count % 4 == 2 ? Signal.ExitLong : Signal.Hold;
        }
    }

    private static Candle K(int i, double o, double h, double l, double c) =>
        new(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero).AddHours(i), o, h, l, c, 1);

    private static List<Candle> Flat(int n) => Enumerable.Range(0, n).Select(i => K(i, 100, 100.01, 99.99, 100)).ToList();

    [Fact]
    public void TradeFrom_WarmupNotTraded_CloseAtEnd_Flattens()
    {
        var c = Flat(60);
        var risk = new RiskSettings(AtrPeriod: 5);
        var r = BacktestEngine.Run(c, new Scripted(_ => Signal.EnterLong), risk, new SimulatedBroker(), 10_000, 30, true);
        Assert.Equal(30, r.Equity.Count);
        Assert.All(r.Trades, t => Assert.True(t.EntryTime >= c[30].Time));
        var t = Assert.Single(r.Trades);
        Assert.Equal(c[^1].Time, t.ExitTime);
        Assert.Equal("fin de ventana", t.ExitReason);
        Assert.Equal(10_000 + t.NetPnl, r.Equity[^1], 6); // position is zero: equity is all cash
    }

    [Fact]
    public void WalkForward_Windows_NoLookahead_ChainedCapital()
    {
        var c = new SyntheticFeed(3).Generate(2000);
        var spies = new List<Spy>();
        var res = WalkForward.Run(c, 300, 100, new RiskSettings(MaxDailyLossPct: 100), new SimulatedBroker(),
            factory: (_, _) => { var s = new Spy(); spies.Add(s); return s; });

        Assert.Equal(17, res.Windows.Count);
        Assert.Equal(c[300].Time, res.Windows[0].TestFrom);
        Assert.Equal(c[399].Time, res.Windows[0].TestTo);
        Assert.Equal(c[400].Time, res.Windows[1].TestFrom);
        Assert.Equal(c[1999].Time, res.Windows[^1].TestTo);
        Assert.Equal(1700, res.Equity.Count);

        Assert.Equal(17 * 10, spies.Count); // 9 grid combos (train only) + the chosen one on test, per window
        for (int w = 0; w < 17; w++)
            for (int j = 0; j < 9; j++)
                Assert.True(spies[w * 10 + j].MaxSeen < res.Windows[w].TestFrom, $"ventana {w}: la optimización vio velas de test");

        double chained = res.Windows.Aggregate(1.0, (a, x) => a * (1 + x.TestReturnPct / 100));
        Assert.Equal(chained - 1, res.OutOfSample.TotalReturnPct / 100, 9);
    }

    [Fact]
    public void Sharpe_UsesCandlesPerYear()
    {
        double[] eq = [100, 102, 101, 104, 103];
        var c = new[] { K(0, 1, 1, 1, 1) };
        double h = Metrics.From(c, eq, [], 100, 0, false, 8760).Sharpe, d = Metrics.From(c, eq, [], 100, 0, false, 365).Sharpe;
        Assert.Equal(Math.Sqrt(365.0 / 8760), d / h, 9);
        Assert.Equal([8760, 2190, 365, 35040], new[] { "1h", "4h", "1d", "15m" }.Select(Intervals.CandlesPerYear));
    }
}
