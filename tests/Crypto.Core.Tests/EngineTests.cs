using Crypto.Backtest;
using Crypto.Core;
using Crypto.MarketData;

namespace Crypto.Core.Tests;

public class IndicatorTests
{
    [Fact]
    public void Sma_Ema_StdDev_MatchHandValues()
    {
        double[] v = [1, 2, 3, 4, 5];
        Assert.Equal(4, Indicators.Sma(v, 3));            // (3+4+5)/3
    }

    [Fact]
    public void Ema_Calculated()
    {
        // seed = mean(1,2,3)=2; k=0.5; 4 -> 3; 5 -> 4
        Assert.Equal(4.0, Indicators.Ema([1, 2, 3, 4, 5], 3)!.Value, 9);
        Assert.Equal(Math.Sqrt(2.0 / 3), Indicators.StdDev([1, 2, 3, 4, 5], 3)!.Value, 9); // values 3,4,5
    }

    [Fact]
    public void Atr_Wilder_MatchesHandValues()
    {
        var t = DateTimeOffset.UnixEpoch;
        Candle[] c = [new(t, 10, 12, 8, 11, 1), new(t, 11, 13, 10, 12, 1), new(t, 12, 12, 9, 10, 1)];
        // TR: 4, max(3,2,1)=3, max(3,0,3)=3 ; period 2: first=3.5 at idx1, then (3.5*1+3)/2=3.25
        Assert.Equal(3.25, Indicators.Atr(c, 2)!.Value, 9);
    }

    [Fact]
    public void InsufficientData_ReturnsNull()
    {
        Assert.Null(Indicators.Sma([1, 2], 3));
        Assert.Null(Indicators.Ema([1, 2], 3));
        Assert.Null(Indicators.StdDev([1, 2], 3));
        Assert.Null(Indicators.Atr([], 3));
    }
}

public class SyntheticFeedTests
{
    [Fact]
    public void SameSeed_SameCandles_OtherSeed_Different()
    {
        var a = new SyntheticFeed(1).Generate(300);
        Assert.Equal(a, new SyntheticFeed(1).Generate(300));
        Assert.NotEqual(a, new SyntheticFeed(2).Generate(300));
    }

    [Fact]
    public void Candles_AreConsistent()
    {
        foreach (var c in new SyntheticFeed(7).Generate(2000))
        {
            Assert.True(c.Low <= Math.Min(c.Open, c.Close) && c.High >= Math.Max(c.Open, c.Close));
            Assert.True(c.Low > 0);
        }
    }
}

public class BacktestTests
{
    private sealed class Scripted(Func<int, Signal> f) : IStrategy
    {
        public string Name => "scripted";
        public Signal OnCandle(IReadOnlyList<Candle> h) => f(h.Count - 1);
    }

    private static Candle K(int i, double o, double h, double l, double c) =>
        new(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero).AddHours(i), o, h, l, c, 1);

    private static List<Candle> Flat(int n) => Enumerable.Range(0, n).Select(i => K(i, 100, 100.01, 99.99, 100)).ToList();

    [Fact]
    public void Entry_FillsAtNextOpen_WithSlippage()
    {
        var c = Flat(20);
        for (int j = 11; j < 20; j++) c[j] = K(j, 101, 101.01, 100.99, 101); // next open differs from close of candle 10
        var r = BacktestEngine.Run(c, new Scripted(i => i == 10 ? Signal.EnterLong : i == 15 ? Signal.ExitLong : Signal.Hold),
            new RiskSettings(AtrPeriod: 5), new SimulatedBroker());
        var t = Assert.Single(r.Trades);
        Assert.Equal(c[11].Time, t.EntryTime);
        Assert.Equal(101 * 1.0005, t.EntryPrice, 9);
        Assert.Equal(c[16].Time, t.ExitTime);
    }

    [Fact]
    public void FeesAndSlippage_NetPnl()
    {
        var b = new SimulatedBroker(10, 5);
        var p = new Portfolio(10_000);
        var t = DateTimeOffset.UnixEpoch;
        b.Buy(p, t, 100, 10, 90);   // fill 100.05, fee 1.0005
        b.Sell(p, t, 110, "x");     // fill 109.945, fee 1.09945
        Assert.Equal(98.95 - 1.0005 - 1.09945, p.Trades[0].NetPnl, 9);
        Assert.Equal(10_000 + p.Trades[0].NetPnl, p.Cash, 9);
        Assert.Equal(1.0005 + 1.09945, p.FeesPaid, 9);
    }

    [Fact]
    public void StopLoss_Gap_FillsAtOpen()
    {
        var b = new SimulatedBroker(0, 0);
        var p = new Portfolio(10_000);
        b.Buy(p, DateTimeOffset.UnixEpoch, 100, 10, 95);
        Assert.True(b.TryStop(p, K(1, 90, 91, 88, 89)));
        Assert.Equal(90, p.Trades[0].ExitPrice, 9);
        // no gap: fills at the stop
        b.Buy(p, DateTimeOffset.UnixEpoch, 100, 10, 95);
        b.TryStop(p, K(2, 99, 99, 94, 96));
        Assert.Equal(95, p.Trades[1].ExitPrice, 9);
    }

    [Fact]
    public void KillSwitch_ClosesAndStopsTrading()
    {
        var c = Flat(40);
        c[22] = K(22, 100, 100, 94, 95); // -5% on a full position, same UTC day
        var risk = new RiskSettings(RiskPerTradePct: 100, StopLossAtrMultiple: 1000, AtrPeriod: 14, MaxPositionPct: 100);
        var r = BacktestEngine.Run(c, new Scripted(_ => Signal.EnterLong), risk, new SimulatedBroker());
        Assert.True(r.Metrics.KillSwitchTriggered);
        var t = Assert.Single(r.Trades);
        Assert.Equal("kill-switch", t.ExitReason);
        Assert.Equal(c[22].Time, r.KillSwitchTime);
        Assert.Equal(r.Equity[22], r.Equity[^1], 9); // flat afterwards
    }

    [Theory]
    [InlineData(10_000, 100, 0.5)]
    [InlineData(10_000, 30_000, 1e-9)]
    [InlineData(500, 2, 0.001)]
    public void Size_NeverExceedsMaxPosition(double equity, double price, double atr)
    {
        var s = new RiskSettings();
        double qty = new RiskManager(s).Size(equity, price, atr);
        Assert.True(qty * price <= equity * s.MaxPositionPct / 100 + 1e-9);
    }

    [Fact]
    public void Metrics_DrawdownAndProfitFactor()
    {
        Trade T(double pnl) => new(default, default, 1, 1, 1, 0, pnl, "x");
        var m = Metrics.From([K(0, 1, 1, 1, 1)], [120, 90, 110], [T(30), T(-10), T(20)], 100, 0, false);
        Assert.Equal(25, m.MaxDrawdownPct, 9);
        Assert.Equal(5, m.ProfitFactor!.Value, 9);
        Assert.Equal(10, m.TotalReturnPct, 9);
        Assert.Null(Metrics.From([K(0, 1, 1, 1, 1)], [100], [T(5)], 100, 0, false).ProfitFactor);
    }
}
