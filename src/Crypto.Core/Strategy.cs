namespace Crypto.Core;

public enum Signal { Hold, EnterLong, ExitLong }

public interface IStrategy
{
    string Name { get; }
    /// <summary>`history` ends at the current closed candle; the strategy never sees the future.</summary>
    Signal OnCandle(IReadOnlyList<Candle> history);
}

public sealed class SmaCrossStrategy(int fast = 20, int slow = 50) : IStrategy
{
    public string Name => $"Cruce SMA {fast}/{slow}";

    public Signal OnCandle(IReadOnlyList<Candle> h)
    {
        if (h.Count < slow + 1) return Signal.Hold;
        double fNow = Mean(h, h.Count, fast), sNow = Mean(h, h.Count, slow);
        double fPrev = Mean(h, h.Count - 1, fast), sPrev = Mean(h, h.Count - 1, slow);
        if (fPrev <= sPrev && fNow > sNow) return Signal.EnterLong;
        if (fPrev >= sPrev && fNow < sNow) return Signal.ExitLong;
        return Signal.Hold;
    }

    // Mean close of the `n` candles ending before index `end` (exclusive).
    private static double Mean(IReadOnlyList<Candle> h, int end, int n)
    {
        double s = 0;
        for (int i = end - n; i < end; i++) s += h[i].Close;
        return s / n;
    }
}

/// <summary>Mean reversion on the z-score of the close: enters at z &lt;= -entryZ, exits at z &gt;= exitZ.</summary>
public sealed class MeanReversionStrategy(int lookback = 20, double entryZ = 2, double exitZ = 0) : IStrategy
{
    public string Name => $"Reversión a la media {lookback}/{entryZ:0.##}/{exitZ:0.##}";

    public Signal OnCandle(IReadOnlyList<Candle> h)
    {
        var z = Indicators.ZScore(StrategyData.Closes(h, lookback), lookback);
        if (z is null) return Signal.Hold;
        if (z <= -entryZ) return Signal.EnterLong;
        if (z >= exitZ) return Signal.ExitLong;
        return Signal.Hold;
    }
}

/// <summary>Donchian breakout: enters when the close beats the previous entryN highs, exits when it loses the previous exitN lows.</summary>
public sealed class BreakoutStrategy(int entryN = 20, int exitN = 10) : IStrategy
{
    public string Name => $"Ruptura {entryN}/{exitN}";

    public Signal OnCandle(IReadOnlyList<Candle> h)
    {
        double close = h[^1].Close;
        if (Indicators.HighestHigh(h, entryN) is { } hi && close > hi) return Signal.EnterLong;
        if (Indicators.LowestLow(h, exitN) is { } lo && close < lo) return Signal.ExitLong;
        return Signal.Hold;
    }
}

public enum RegimeKind { Trend, Range }

/// <summary>Lets EnterLong through only in the given regime (fixed thresholds, not optimized). Exits are never filtered.</summary>
public sealed class RegimeFilter(IStrategy inner, RegimeKind kind) : IStrategy
{
    public const int TrendSma = 200, ErPeriod = 20;
    public const double ErThreshold = 0.3;

    public string Name => $"{inner.Name} + filtro ({(kind == RegimeKind.Trend ? "tendencia" : "lateral")})";

    public Signal OnCandle(IReadOnlyList<Candle> h)
    {
        var s = inner.OnCandle(h);
        return s == Signal.EnterLong && !InRegime(h) ? Signal.Hold : s;
    }

    private bool InRegime(IReadOnlyList<Candle> h)
    {
        var er = Indicators.EfficiencyRatio(StrategyData.Closes(h, ErPeriod + 1), ErPeriod);
        if (er is null) return false;
        if (kind == RegimeKind.Range) return er < ErThreshold;
        var sma = Indicators.Sma(StrategyData.Closes(h, TrendSma), TrendSma);
        return sma is not null && h[^1].Close > sma && er >= ErThreshold;
    }
}

internal static class StrategyData
{
    /// <summary>The last `n` closes (fewer if the history is shorter): indicators only need the tail, never the whole history.</summary>
    public static double[] Closes(IReadOnlyList<Candle> h, int n)
    {
        int k = Math.Min(n, h.Count);
        var a = new double[k];
        for (int i = 0; i < k; i++) a[i] = h[h.Count - k + i].Close;
        return a;
    }
}
