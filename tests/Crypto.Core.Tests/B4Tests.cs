using Crypto.Backtest;
using Crypto.Core;
using Crypto.MarketData;

namespace Crypto.Core.Tests;

public class B4Tests
{
    private static List<Candle> Closes(params double[] c) =>
        c.Select((x, i) => new Candle(DateTimeOffset.UnixEpoch.AddHours(i), x, x, x, x, 1)).ToList();

    private sealed class Fixed(Signal s) : IStrategy
    {
        public string Name => "fijo";
        public Signal OnCandle(IReadOnlyList<Candle> h) => s;
    }

    [Fact]
    public void Indicators_MatchHandValues()
    {
        double sd = Math.Sqrt(2.0 / 3); // last 3 values: 3,4,5
        Assert.Equal(1 / sd, Indicators.ZScore([1, 2, 3, 4, 5], 3)!.Value, 9);
        var (m, u, l) = Indicators.Bollinger([1, 2, 3, 4, 5], 3, 2)!.Value;
        Assert.Equal((4, 4 + 2 * sd, 4 - 2 * sd), (m, u, l));
        Assert.Equal(1.0, Indicators.EfficiencyRatio([1, 2, 3, 4, 5], 4)!.Value, 9);       // straight line
        Assert.Equal(2.0 / 6, Indicators.EfficiencyRatio([1, 3, 2, 4, 3], 4)!.Value, 9);   // |3-1| / (2+1+2+1)
        Assert.Null(Indicators.ZScore([5, 5, 5], 3));                                      // sd = 0
        Assert.Null(Indicators.EfficiencyRatio([1, 2, 3], 3));                             // needs n+1 values
    }

    [Fact]
    public void HighestHigh_LowestLow_ExcludeCurrentCandle()
    {
        var t = DateTimeOffset.UnixEpoch;
        Candle[] c = [new(t, 0, 5, 1, 0, 1), new(t, 0, 8, 2, 0, 1), new(t, 0, 6, 3, 0, 1), new(t, 0, 99, -99, 0, 1)];
        Assert.Equal(8, Indicators.HighestHigh(c, 3));
        Assert.Equal(1, Indicators.LowestLow(c, 3));
        Assert.Equal(8, Indicators.HighestHigh(c, 2));  // candles 1 and 2
        Assert.Equal(2, Indicators.LowestLow(c, 2));
        Assert.Null(Indicators.HighestHigh(c, 4));
    }

    [Fact]
    public void MeanReversion_EntersBelowAndExitsAboveTheMean()
    {
        var s = new MeanReversionStrategy(5, 1.5, 0);
        Assert.Equal(Signal.EnterLong, s.OnCandle(Closes(10, 10, 10, 10, 5)));  // z = -2
        Assert.Equal(Signal.ExitLong, s.OnCandle(Closes(10, 10, 10, 10, 15)));  // z = +2
        Assert.Equal(Signal.Hold, s.OnCandle(Closes(10, 10, 10, 10, 10)));      // sd = 0
        Assert.Equal(Signal.Hold, s.OnCandle(Closes(10, 10, 5)));               // not enough data
    }

    [Fact]
    public void Breakout_EntersOnPreviousHighAndExitsOnPreviousLow()
    {
        var s = new BreakoutStrategy(3, 2);
        Assert.Equal(Signal.EnterLong, s.OnCandle(Closes(10, 11, 12, 11, 13)));
        Assert.Equal(Signal.ExitLong, s.OnCandle(Closes(10, 11, 12, 11, 9)));
        Assert.Equal(Signal.Hold, s.OnCandle(Closes(10, 11, 12, 11, 12)));      // equal to the max is not a breakout
    }

    [Fact]
    public void RegimeFilter_BlocksEntriesOutOfRegime_NeverExits()
    {
        var line = Closes(Enumerable.Range(0, 250).Select(i => 100.0 + i).ToArray());          // trend: ER = 1, above SMA(200)
        var zigzag = Closes(Enumerable.Range(0, 250).Select(i => 100.0 + i % 2).ToArray());    // noise: ER ~ 0
        var enter = new Fixed(Signal.EnterLong);

        Assert.Equal(Signal.EnterLong, new RegimeFilter(enter, RegimeKind.Trend).OnCandle(line));
        Assert.Equal(Signal.Hold, new RegimeFilter(enter, RegimeKind.Trend).OnCandle(zigzag));
        Assert.Equal(Signal.Hold, new RegimeFilter(enter, RegimeKind.Trend).OnCandle(line.Take(100).ToList())); // no SMA(200) yet
        Assert.Equal(Signal.EnterLong, new RegimeFilter(enter, RegimeKind.Range).OnCandle(zigzag));
        Assert.Equal(Signal.Hold, new RegimeFilter(enter, RegimeKind.Range).OnCandle(line));
        Assert.Equal(Signal.ExitLong, new RegimeFilter(new Fixed(Signal.ExitLong), RegimeKind.Trend).OnCandle(Closes(1, 2)));
    }

    [Fact]
    public void Catalog_Defaults_Ranges_And_Rules()
    {
        Assert.Equal(["sma-cross", "mean-reversion", "breakout"], StrategyCatalog.All.Select(s => s.Id));
        Assert.Equal(new Dictionary<string, double> { ["fast"] = 20, ["slow"] = 50 }, StrategyCatalog.Resolve("sma-cross", null));
        Assert.Equal(new Dictionary<string, double> { ["lookback"] = 20, ["entryZ"] = 2, ["exitZ"] = 0 }, StrategyCatalog.Resolve("mean-reversion", null));
        Assert.Equal(new Dictionary<string, double> { ["entryN"] = 20, ["exitN"] = 10 }, StrategyCatalog.Resolve("breakout", new Dictionary<string, double>()));
        Assert.IsType<RegimeFilter>(StrategyCatalog.Create("breakout", null, true));

        void Bad(string id, string msg, params (string, double)[] p) =>
            Assert.Contains(msg, Assert.Throws<ArgumentException>(() => StrategyCatalog.Create(id, p.ToDictionary(x => x.Item1, x => x.Item2))).Message);
        Bad("sma-cross", "rápida debe ser menor", ("fast", 50), ("slow", 50));
        Bad("sma-cross", "entre", ("fast", 1));
        Bad("sma-cross", "entero", ("fast", 10.5));
        Bad("mean-reversion", "salida", ("entryZ", 1), ("exitZ", -1));
        Bad("mean-reversion", "entre", ("entryZ", 9));
        Bad("breakout", "menor que el máximo", ("entryN", 10), ("exitN", 10));
        Bad("breakout", "desconocido", ("foo", 1));
        Assert.Contains("desconocida", Assert.Throws<ArgumentException>(() => StrategyCatalog.Create("x", null)).Message);
    }

    private static readonly RiskSettings Risk = new(MaxDailyLossPct: 100);

    [Fact]
    public void WalkForward_SmaGridThroughCatalog_EqualsOldOverload()
    {
        var c = new SyntheticFeed(42).Generate(2000);
        var old = WalkForward.Run(c, 300, 100, Risk, new SimulatedBroker());

        var gen = WalkForward.Run(c, 300, 100, Risk, new SimulatedBroker(), StrategyCatalog.Grid("sma-cross"), p => StrategyCatalog.Create("sma-cross", p));

        Assert.Equal(old.OutOfSample, gen.OutOfSample);
        Assert.Equal(old.Equity, gen.Equity);
        Assert.Equal(old.Windows.Select(w => (w.Fast, w.Slow)), gen.Windows.Select(w => (w.Fast, w.Slow)));
        Assert.All(gen.Windows.Where(w => w.Fast is not null), w => Assert.Equal(w.Fast, (int)w.Params!["fast"]));
        Assert.Equal([9, 6, 3], new[] { "sma-cross", "mean-reversion", "breakout" }.Select(i => StrategyCatalog.Grid(i).Count));
    }

    [Fact]
    public void Compare_SixSortedRows_UntilExcludesLaterCandles()
    {
        var c = new SyntheticFeed(42).Generate(3000);
        var until = c[2000].Time;

        var res = Compare.Run(c, until, 300, 100, Risk, new SimulatedBroker(), 10_000, 8760)!;
        var direct = Compare.Run(c.Take(2000).ToList(), null, 300, 100, Risk, new SimulatedBroker(), 10_000, 8760)!;

        Assert.Equal(6, res.Rows.Count);
        Assert.Equal(res.Rows.OrderByDescending(r => r.Metrics.TotalReturnPct).Select(r => (r.Strategy, r.RegimeFilter)), res.Rows.Select(r => (r.Strategy, r.RegimeFilter)));
        Assert.Equal(6, res.Rows.Select(r => (r.Strategy, r.RegimeFilter)).Distinct().Count());
        Assert.True(res.To < until);
        Assert.Equal(direct.To, res.To);
        Assert.Equal(direct.Rows.Select(r => r.Metrics), res.Rows.Select(r => r.Metrics)); // rows may tie only if equal, order is stable by sort
        Assert.Null(Compare.Run(c.Take(350).ToList(), null, 300, 100, Risk, new SimulatedBroker(), 10_000, 8760));
    }
}
