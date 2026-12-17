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
