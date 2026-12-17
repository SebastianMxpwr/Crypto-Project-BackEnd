using Crypto.Backtest;
using Crypto.Core;
using Crypto.MarketData;

namespace Crypto.Core.Tests;

public class BotSessionTests
{
    [Fact]
    public void CandleByCandle_GivesSameMetricsAsEngineRun()
    {
        var candles = new SyntheticFeed(42).Generate(2000);
        var risk = new RiskSettings();
        var expected = BacktestEngine.Run(candles, new SmaCrossStrategy(20, 50), risk, new SimulatedBroker());

        var s = new BotSession(new SmaCrossStrategy(20, 50), risk, new SimulatedBroker());
        foreach (var c in candles) s.OnCandle(c);

        Assert.Equal(expected.Metrics, s.Metrics());
        Assert.Equal(expected.Equity, s.EquityCurve);
        Assert.Equal(expected.Trades, s.Trades);
        Assert.True(expected.Metrics.Trades > 0);
    }

    [Fact]
    public void Close_SellsOpenPositionWithReason()
    {
        var candles = new SyntheticFeed(42).Generate(2000);
        var s = new BotSession(new SmaCrossStrategy(20, 50), new RiskSettings(), new SimulatedBroker());
        foreach (var c in candles)
        {
            s.OnCandle(c);
            if (s.Portfolio.InPosition) break;
        }
        Assert.True(s.Portfolio.InPosition);
        s.Close("detenido");
        Assert.False(s.Portfolio.InPosition);
        Assert.Equal("detenido", s.Trades[^1].ExitReason);
    }
}
