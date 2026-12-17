namespace Crypto.Core;

public record Trade(DateTimeOffset EntryTime, DateTimeOffset ExitTime, double EntryPrice, double ExitPrice,
    double Qty, double Fees, double NetPnl, string ExitReason);

public sealed class Portfolio(double cash)
{
    public double Cash { get; internal set; } = cash;
    public double Qty { get; internal set; }
    public double EntryPrice { get; internal set; }
    public DateTimeOffset EntryTime { get; internal set; }
    public double StopPrice { get; internal set; }
    internal double EntryFee;
    public double FeesPaid { get; internal set; }
    public List<Trade> Trades { get; } = [];
    public bool InPosition => Qty > 0;
    public double Equity(double price) => Cash + Qty * price;
}

public sealed class SimulatedBroker(double feeBps = 10, double slippageBps = 5)
{
    public double FeeBps => feeBps;
    public double SlippageBps => slippageBps;

    /// <summary>Buys at refPrice plus adverse slippage; fee on notional. Qty is trimmed if cash cannot cover it.</summary>
    public void Buy(Portfolio p, DateTimeOffset time, double refPrice, double qty, double stop)
    {
        double fill = refPrice * (1 + slippageBps / 1e4);
        qty = Math.Min(qty, p.Cash / (fill * (1 + feeBps / 1e4)));
        if (qty <= 0) return;
        double fee = qty * fill * feeBps / 1e4;
        p.Cash -= qty * fill + fee;
        p.FeesPaid += fee;
        p.Qty = qty; p.EntryPrice = fill; p.EntryTime = time; p.StopPrice = stop; p.EntryFee = fee;
    }

    public void Sell(Portfolio p, DateTimeOffset time, double refPrice, string reason)
    {
        if (!p.InPosition) return;
        double fill = refPrice * (1 - slippageBps / 1e4);
        double fee = p.Qty * fill * feeBps / 1e4;
        p.Cash += p.Qty * fill - fee;
        p.FeesPaid += fee;
        double net = (fill - p.EntryPrice) * p.Qty - p.EntryFee - fee;
        p.Trades.Add(new Trade(p.EntryTime, time, p.EntryPrice, fill, p.Qty, p.EntryFee + fee, net, reason));
        p.Qty = 0;
    }

    /// <summary>If the candle's Low touches the stop, exits at min(stop, Open) so a gap down fills at the open.</summary>
    public bool TryStop(Portfolio p, Candle c)
    {
        if (!p.InPosition || c.Low > p.StopPrice) return false;
        Sell(p, c.Time, Math.Min(p.StopPrice, c.Open), "stop-loss");
        return true;
    }
}
