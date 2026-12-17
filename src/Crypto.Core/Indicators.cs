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

    /// <summary>(last - SMA) / StdDev over the last `period` values; null when short of data or the deviation is 0.</summary>
    public static double? ZScore(IReadOnlyList<double> v, int period)
    {
        var mean = Sma(v, period);
        var sd = StdDev(v, period);
        return mean is null || sd is null or 0 ? null : (v[^1] - mean.Value) / sd.Value;
    }

    public static (double Middle, double Upper, double Lower)? Bollinger(IReadOnlyList<double> v, int period, double k)
    {
        var mean = Sma(v, period);
        var sd = StdDev(v, period);
        return mean is null || sd is null ? null : (mean.Value, mean.Value + k * sd.Value, mean.Value - k * sd.Value);
    }

    /// <summary>Highest High of the `n` candles BEFORE the last one (the current candle is excluded so a breakout is real).</summary>
    public static double? HighestHigh(IReadOnlyList<Candle> c, int n)
    {
        if (n < 1 || c.Count < n + 1) return null;
        double m = double.MinValue;
        for (int i = c.Count - 1 - n; i < c.Count - 1; i++) m = Math.Max(m, c[i].High);
        return m;
    }

    public static double? LowestLow(IReadOnlyList<Candle> c, int n)
    {
        if (n < 1 || c.Count < n + 1) return null;
        double m = double.MaxValue;
        for (int i = c.Count - 1 - n; i < c.Count - 1; i++) m = Math.Min(m, c[i].Low);
        return m;
    }

    /// <summary>Kaufman efficiency ratio: |c[t] - c[t-n]| / sum |c[i] - c[i-1]|; 0 = pure noise, 1 = straight line. Null without data or movement.</summary>
    public static double? EfficiencyRatio(IReadOnlyList<double> v, int n)
    {
        if (n < 1 || v.Count < n + 1) return null;
        double path = 0;
        for (int i = v.Count - n; i < v.Count; i++) path += Math.Abs(v[i] - v[i - 1]);
        return path == 0 ? null : Math.Abs(v[^1] - v[v.Count - 1 - n]) / path;
    }
}
