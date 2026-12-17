namespace Crypto.Core;

public record RiskSettings(
    double RiskPerTradePct = 1,
    double StopLossAtrMultiple = 2,
    int AtrPeriod = 14,
    double MaxPositionPct = 25,
    double MaxDailyLossPct = 3);

public sealed class RiskManager(RiskSettings s)
{
    private DateOnly? _day;
    private double _dayStartEquity;

    public double DayStartEquity => _dayStartEquity;
    public bool KillSwitchTriggered { get; private set; }
    public DateTimeOffset? KillSwitchTime { get; private set; }

    /// <summary>Units to buy: the smaller of the risk-based size and the max-position cap.</summary>
    public double Size(double equity, double price, double atr) =>
        Math.Min(equity * s.RiskPerTradePct / 100 / (atr * s.StopLossAtrMultiple), equity * s.MaxPositionPct / 100 / price);

    public double StopPrice(double entry, double atr) => entry - s.StopLossAtrMultiple * atr;

    /// <summary>Call once per candle close. `equityBefore` is the equity at the previous close (start of day reference).</summary>
    public bool Update(DateTimeOffset time, double equityBefore, double equityNow)
    {
        var day = DateOnly.FromDateTime(time.UtcDateTime);
        if (_day != day) { _day = day; _dayStartEquity = equityBefore; }
        if (!KillSwitchTriggered && equityNow <= _dayStartEquity * (1 - s.MaxDailyLossPct / 100))
        {
            KillSwitchTriggered = true;
            KillSwitchTime = time;
        }
        return KillSwitchTriggered;
    }
}
