using Crypto.Core;

namespace Crypto.Backtest;

public record Metrics(double TotalReturnPct, double BuyHoldReturnPct, double MaxDrawdownPct, double Sharpe,
    double WinRatePct, double? ProfitFactor, int Trades, double FeesPaid, bool KillSwitchTriggered)
{
    public static Metrics From(IReadOnlyList<Candle> candles, IReadOnlyList<double> equity, IReadOnlyList<Trade> trades,
        double initialCash, double feesPaid, bool kill, int candlesPerYear = 8760)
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
        double sharpe = sd > 0 ? returns.Average() / sd * Math.Sqrt(candlesPerYear) : 0; // rf = 0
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
        SimulatedBroker broker, double initialCash = 10_000, int tradeFrom = 0, bool closeAtEnd = false,
        int candlesPerYear = 8760)
    {
        var pf = new Portfolio(initialCash);
        var rm = new RiskManager(risk);
        var equity = new List<double>(candles.Count - tradeFrom);
        Signal pending = Signal.Hold;
        double pendingAtr = 0;

        // Candles before tradeFrom are warm-up only: the strategy sees them through the history, nothing is traded or counted.
        for (int i = tradeFrom; i < candles.Count; i++)
        {
            var c = candles[i];
            double before = equity.Count == 0 ? initialCash : equity[^1];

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

        if (closeAtEnd && pf.InPosition)
        {
            broker.Sell(pf, candles[^1].Time, candles[^1].Close, "fin de ventana");
            equity[^1] = pf.Equity(candles[^1].Close);
        }

        var m = Metrics.From(tradeFrom == 0 ? candles : candles.Skip(tradeFrom).ToList(), equity, pf.Trades, initialCash, pf.FeesPaid, rm.KillSwitchTriggered, candlesPerYear);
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

public static class Intervals
{
    /// <summary>Candles per year for a Binance-style interval ("15m", "1h", "4h", "1d", "1w").</summary>
    public static int CandlesPerYear(string interval)
    {
        if (interval.Length < 2 || !int.TryParse(interval[..^1], out int n) || n < 1)
            throw new ArgumentException($"Intervalo no válido: {interval}");
        int minutes = interval[^1] switch { 'm' => n, 'h' => n * 60, 'd' => n * 1440, 'w' => n * 10080,
            _ => throw new ArgumentException($"Intervalo no válido: {interval}") };
        return 525_600 / minutes;
    }
}
