using Crypto.Core;

namespace Crypto.Backtest;

public record WindowResult(int Index, DateTimeOffset TestFrom, DateTimeOffset TestTo, int? Fast, int? Slow,
    double? TrainSharpe, double TestReturnPct, int TestTrades, bool KillSwitch);

public record WalkForwardResult(IReadOnlyList<WindowResult> Windows, Metrics OutOfSample, IReadOnlyList<double> Equity);

public static class WalkForward
{
    private static readonly int[] Fasts = [10, 20, 30];
    private static readonly int[] Slows = [50, 100, 150];
    private const int MinTrainTrades = 5;

    /// <summary>
    /// Sliding windows of `train` + `test` candles, advancing `test`. Parameters are picked on train only (Sharpe),
    /// then run on test with the previous train candles as warm-up; capital is chained between windows.
    /// </summary>
    public static WalkForwardResult Run(IReadOnlyList<Candle> candles, int train, int test, RiskSettings risk,
        SimulatedBroker broker, double initialCash = 10_000, int candlesPerYear = 8760,
        Func<int, int, IStrategy>? factory = null)
    {
        factory ??= (f, s) => new SmaCrossStrategy(f, s);
        var windows = new List<WindowResult>();
        var equity = new List<double>();
        var trades = new List<Trade>();
        double cash = initialCash, fees = 0;
        bool anyKill = false;
        int w = 0, firstTest = -1, lastEnd = 0;

        for (int s = 0; s + train + test <= candles.Count; s += test, w++)
        {
            int testStart = s + train, end = testStart + test;
            var trainSlice = candles.Skip(s).Take(train).ToList();
            int? bf = null, bs = null;
            double? best = null;
            foreach (var f in Fasts)
                foreach (var sl in Slows.Where(x => f < x))
                {
                    var m = BacktestEngine.Run(trainSlice, factory(f, sl), risk, broker, initialCash, candlesPerYear: candlesPerYear).Metrics;
                    if (m.Trades < MinTrainTrades) continue;
                    if (best is null || m.Sharpe > best) { best = m.Sharpe; bf = f; bs = sl; }
                }

            if (firstTest < 0) firstTest = testStart;
            lastEnd = end;
            double startCash = cash;
            bool kill = false;
            int nTrades = 0;
            if (bf is null) equity.AddRange(Enumerable.Repeat(cash, test)); // no qualifying params: stay in cash
            else
            {
                var r = BacktestEngine.Run(candles.Skip(s).Take(train + test).ToList(), factory(bf.Value, bs!.Value), risk, broker,
                    cash, train, true, candlesPerYear);
                equity.AddRange(r.Equity);
                trades.AddRange(r.Trades);
                fees += r.Metrics.FeesPaid;
                cash = r.Equity[^1];
                kill = r.Metrics.KillSwitchTriggered;
                anyKill |= kill;
                nTrades = r.Trades.Count;
            }
            windows.Add(new WindowResult(w, candles[testStart].Time, candles[end - 1].Time, bf, bs, best,
                (cash / startCash - 1) * 100, nTrades, kill));
        }

        var oos = firstTest < 0 ? [] : candles.Skip(firstTest).Take(lastEnd - firstTest).ToList();
        var agg = Metrics.From(oos, equity, trades, initialCash, fees, anyKill, candlesPerYear);
        return new WalkForwardResult(windows, agg, equity);
    }
}
