namespace Crypto.Core;

/// <summary>Each indicator returns the value at the last index, or null when there is not enough data.</summary>
public static class Indicators
{
    public static double? Sma(IReadOnlyList<double> v, int period)
    {
        if (period < 1 || v.Count < period) return null;
        double s = 0;
        for (int i = v.Count - period; i < v.Count; i++) s += v[i];
        return s / period;
    }

    public static double? Ema(IReadOnlyList<double> v, int period)
    {
        if (period < 1 || v.Count < period) return null;
        double ema = 0;
        for (int i = 0; i < period; i++) ema += v[i];
        ema /= period; // seed with SMA of the first `period` values
        double k = 2.0 / (period + 1);
        for (int i = period; i < v.Count; i++) ema = v[i] * k + ema * (1 - k);
        return ema;
    }

    /// <summary>Population standard deviation of the last `period` values.</summary>
    public static double? StdDev(IReadOnlyList<double> v, int period)
    {
        var mean = Sma(v, period);
        if (mean is null) return null;
        double s = 0;
        for (int i = v.Count - period; i < v.Count; i++) s += (v[i] - mean.Value) * (v[i] - mean.Value);
        return Math.Sqrt(s / period);
    }

    /// <summary>Wilder ATR: first value is the mean of the first `period` true ranges (TR of candle 0 = High-Low).</summary>
    public static double? Atr(IReadOnlyList<Candle> c, int period)
    {
        if (period < 1 || c.Count < period) return null;
        double atr = 0;
        for (int i = 0; i < c.Count; i++)
        {
            double tr = c[i].High - c[i].Low;
            if (i > 0) tr = Math.Max(tr, Math.Max(Math.Abs(c[i].High - c[i - 1].Close), Math.Abs(c[i].Low - c[i - 1].Close)));
            if (i < period) { atr += tr; if (i == period - 1) atr /= period; }
            else atr = (atr * (period - 1) + tr) / period;
        }
        return atr;
    }
}
