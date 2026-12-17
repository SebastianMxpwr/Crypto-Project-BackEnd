using Crypto.Core;

namespace Crypto.Backtest;

public record Metrics(double TotalReturnPct, double BuyHoldReturnPct, double MaxDrawdownPct, double Sharpe,
    double WinRatePct, double? ProfitFactor, int Trades, double FeesPaid, bool KillSwitchTriggered)
{
    public static Metrics From(IReadOnlyList<Candle> candles, IReadOnlyList<double> equity, IReadOnlyList<Trade> trades,
        double initialCash, double feesPaid, bool kill)
    {
        double peak = initialCash, maxDd = 0, prev = initialCash;
        var returns = new List<double>(equity.Count);
        foreach (var e in equity)
        {
            peak = Math.Max(peak, e);
            maxDd = Math.Max(maxDd, (peak - e) / peak * 100);
            returns.Add(e / prev - 1);
            prev = e;
        }
        double sd = Indicators.StdDev(returns, returns.Count) ?? 0;
        double sharpe = sd > 0 ? returns.Average() / sd * Math.Sqrt(8760) : 0; // hourly candles, rf = 0
        double gain = trades.Where(t => t.NetPnl > 0).Sum(t => t.NetPnl);
        double loss = -trades.Where(t => t.NetPnl < 0).Sum(t => t.NetPnl);
        double final = equity.Count > 0 ? equity[^1] : initialCash;
        double bh = candles.Count > 0 ? (candles[^1].Close / candles[0].Close - 1) * 100 : 0;
        return new Metrics((final / initialCash - 1) * 100, bh, maxDd, sharpe,
            trades.Count > 0 ? trades.Count(t => t.NetPnl > 0) * 100.0 / trades.Count : 0,
            loss > 0 ? gain / loss : null, trades.Count, feesPaid, kill);
    }
}

public record BacktestResult(IReadOnlyList<Trade> Trades, IReadOnlyList<double> Equity, Metrics Metrics, DateTimeOffset? KillSwitchTime);

public static class BacktestEngine
{
    public static BacktestResult Run(IReadOnlyList<Candle> candles, IStrategy strategy, RiskSettings risk,
        SimulatedBroker broker, double initialCash = 10_000)
    {
        var pf = new Portfolio(initialCash);
        var rm = new RiskManager(risk);
        var equity = new List<double>(candles.Count);
        Signal pending = Signal.Hold;
        double pendingAtr = 0;

        for (int i = 0; i < candles.Count; i++)
        {
            var c = candles[i];
            double before = i == 0 ? initialCash : equity[i - 1];

            // 1. Orders decided at the previous close fill at this candle's Open.
            if (pending == Signal.EnterLong && !pf.InPosition && !rm.KillSwitchTriggered)
            {
                double qty = rm.Size(pf.Equity(c.Open), c.Open, pendingAtr);
                broker.Buy(pf, c.Time, c.Open, qty, rm.StopPrice(c.Open, pendingAtr));
            }
            else if (pending == Signal.ExitLong) broker.Sell(pf, c.Time, c.Open, "señal");
            pending = Signal.Hold;

            // 2. Stop-loss, then mark to the Close and check the daily-loss kill switch.
            broker.TryStop(pf, c);
            double eq = pf.Equity(c.Close);
            if (rm.Update(c.Time, before, eq) && pf.InPosition)
            {
                broker.Sell(pf, c.Time, c.Close, "kill-switch");
                eq = pf.Equity(c.Close);
            }
            equity.Add(eq);

            // 3. Decide with history up to this closed candle.
            if (rm.KillSwitchTriggered) continue;
            var h = new Prefix(candles, i + 1);
            pending = strategy.OnCandle(h);
            if (pending == Signal.EnterLong)
            {
                var atr = Indicators.Atr(h, risk.AtrPeriod);
                if (atr is null || pf.InPosition) pending = Signal.Hold; else pendingAtr = atr.Value;
            }
        }

        var m = Metrics.From(candles, equity, pf.Trades, initialCash, pf.FeesPaid, rm.KillSwitchTriggered);
        return new BacktestResult(pf.Trades, equity, m, rm.KillSwitchTime);
    }

    // Read-only view of the first n candles: the strategy cannot index into the future.
    private sealed class Prefix(IReadOnlyList<Candle> src, int n) : IReadOnlyList<Candle>
    {
        public int Count => n;
        public Candle this[int i] => i < n ? src[i] : throw new IndexOutOfRangeException();
        public IEnumerator<Candle> GetEnumerator() { for (int i = 0; i < n; i++) yield return src[i]; }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
