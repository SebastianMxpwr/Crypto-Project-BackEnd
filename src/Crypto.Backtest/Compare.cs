using Crypto.Core;

namespace Crypto.Backtest;

public record CompareRow(string Strategy, string Name, bool RegimeFilter, Metrics Metrics);
public record CompareResult(IReadOnlyList<CompareRow> Rows, double BuyHoldReturnPct, DateTimeOffset From, DateTimeOffset To, int Windows, string Note);

public static class Compare
{
    public const string Note = "Comparar varias estrategias y quedarse con la mejor también es sobreajuste: confirma la elegida en el año reservado antes de sacar conclusiones.";

    /// <summary>Default windows: 180 days of train and 30 of test, expressed in candles of the interval.</summary>
    public static (int Train, int Test) DefaultWindows(string interval) =>
        (180 * Intervals.CandlesPerYear(interval) / 365, 30 * Intervals.CandlesPerYear(interval) / 365);

    /// <summary>
    /// Walk-forward of the 3 strategies x {without, with regime filter} over the candles before `until` (null = all),
    /// rows sorted by out-of-sample return. Null when there are fewer candles than train + test.
    /// </summary>
    public static CompareResult? Run(IReadOnlyList<Candle> all, DateTimeOffset? until, int train, int test, RiskSettings risk,
        SimulatedBroker broker, double initialCash, int candlesPerYear)
    {
        var candles = until is null ? all : [.. all.Where(c => c.Time < until)];
        var combos = (from s in StrategyCatalog.All from f in new[] { false, true } select (s, f)).ToArray();
        var results = new WalkForwardResult[combos.Length];
        // The engine shares no state between runs: the 6 walk-forwards are independent.
        Parallel.For(0, combos.Length, i =>
        {
            var (s, f) = combos[i];
            results[i] = WalkForward.Run(candles, train, test, risk, broker, StrategyCatalog.Grid(s.Id),
                p => StrategyCatalog.Create(s.Id, p, f), initialCash, candlesPerYear);
        });
        if (results[0].Windows.Count == 0) return null;

        var rows = combos.Select((c, i) => new CompareRow(c.s.Id, c.s.Name, c.f, results[i].OutOfSample))
            .OrderByDescending(r => r.Metrics.TotalReturnPct).ToList();
        var w = results[0].Windows;
        return new CompareResult(rows, results[0].OutOfSample.BuyHoldReturnPct, w[0].TestFrom, w[^1].TestTo, w.Count, Note);
    }
}
