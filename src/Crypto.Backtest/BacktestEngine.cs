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
        var session = new BotSession(strategy, risk, broker, initialCash, candlesPerYear);
        // Candles before tradeFrom are warm-up only: the strategy sees them through the history, nothing is traded or counted.
        for (int i = 0; i < candles.Count; i++)
            if (i < tradeFrom) session.Warm(candles[i]); else session.OnCandle(candles[i]);
        if (closeAtEnd) session.Close("fin de ventana");
        return session.Result();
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
