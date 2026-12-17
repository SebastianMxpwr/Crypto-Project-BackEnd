using Crypto.Core;

namespace Crypto.Backtest;

/// <summary>
/// One simulated trading session fed one closed candle at a time. The single code path behind both
/// BacktestEngine.Run (loop over a list) and the live bot (candles arriving from a feed).
/// </summary>
public sealed class BotSession
{
    private readonly IStrategy _strategy;
    private readonly RiskSettings _risk;
    private readonly SimulatedBroker _broker;
    private readonly RiskManager _rm;
    private readonly Portfolio _pf;
    private readonly double _initialCash;
    private readonly int _candlesPerYear;
    private readonly List<Candle> _history = [];
    private readonly List<double> _equity = [];
    private Candle? _first, _last; // first/last traded candle (buy & hold reference)
    private Signal _pending = Signal.Hold;
    private double _pendingAtr;

    public BotSession(IStrategy strategy, RiskSettings risk, SimulatedBroker broker, double initialCash = 10_000, int candlesPerYear = 8760)
    {
        (_strategy, _risk, _broker, _initialCash, _candlesPerYear) = (strategy, risk, broker, initialCash, candlesPerYear);
        _pf = new Portfolio(initialCash);
        _rm = new RiskManager(risk);
    }

    public double InitialCash => _initialCash;
    public double Equity => _equity.Count == 0 ? _initialCash : _equity[^1];
    public double Cash => _pf.Cash;
    public Portfolio Portfolio => _pf;
    public IReadOnlyList<Trade> Trades => _pf.Trades;
    public IReadOnlyList<double> EquityCurve => _equity;
    public bool KillSwitchTriggered => _rm.KillSwitchTriggered;
    public DateTimeOffset? KillSwitchTime => _rm.KillSwitchTime;
    public double DayStartEquity => _rm.DayStartEquity;
    public double MaxDailyLossPct => _risk.MaxDailyLossPct;
    public int CandlesProcessed => _equity.Count;

    /// <summary>History only: the strategy will see it, nothing is traded or counted.</summary>
    public void Warm(Candle c) => _history.Add(c);

    public void OnCandle(Candle c)
    {
        _history.Add(c);
        _first ??= c;
        _last = c;
        double before = Equity;

        // 1. Orders decided at the previous close fill at this candle's Open.
        if (_pending == Signal.EnterLong && !_pf.InPosition && !_rm.KillSwitchTriggered)
        {
            double qty = _rm.Size(_pf.Equity(c.Open), c.Open, _pendingAtr);
            _broker.Buy(_pf, c.Time, c.Open, qty, _rm.StopPrice(c.Open, _pendingAtr));
        }
        else if (_pending == Signal.ExitLong) _broker.Sell(_pf, c.Time, c.Open, "señal");
        _pending = Signal.Hold;

        // 2. Stop-loss, then mark to the Close and check the daily-loss kill switch.
        _broker.TryStop(_pf, c);
        double eq = _pf.Equity(c.Close);
        if (_rm.Update(c.Time, before, eq) && _pf.InPosition)
        {
            _broker.Sell(_pf, c.Time, c.Close, "kill-switch");
            eq = _pf.Equity(c.Close);
        }
        _equity.Add(eq);

        // 3. Decide with history up to this closed candle.
        if (_rm.KillSwitchTriggered) return;
        _pending = _strategy.OnCandle(_history);
        if (_pending == Signal.EnterLong)
        {
            var atr = Indicators.Atr(_history, _risk.AtrPeriod);
            if (atr is null || _pf.InPosition) _pending = Signal.Hold; else _pendingAtr = atr.Value;
        }
    }

    /// <summary>Sells any open position at the last close (end of window, manual stop).</summary>
    public void Close(string reason)
    {
        if (_last is null || !_pf.InPosition) return;
        _broker.Sell(_pf, _last.Time, _last.Close, reason);
        _equity[^1] = _pf.Equity(_last.Close);
    }

    public Metrics Metrics() => Backtest.Metrics.From(_first is null ? [] : [_first, _last!], _equity, _pf.Trades, _initialCash,
        _pf.FeesPaid, _rm.KillSwitchTriggered, _candlesPerYear); // Metrics only reads the first and last candle

    public BacktestResult Result() => new(_pf.Trades, _equity, Metrics(), _rm.KillSwitchTime);
}
