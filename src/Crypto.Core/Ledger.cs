namespace Crypto.Core;

public record PortfolioTrade(long Id, string CoinId, string Side, decimal Quantity, decimal PriceUsd, DateTimeOffset ExecutedAt);

public record Position(string CoinId, decimal Quantity, decimal AvgCostUsd, decimal CostBasisUsd, decimal RealizedPnlUsd);

/// <summary>Sale of <paramref name="Quantity"/> units of <paramref name="CoinId"/> that exceeds what was held.</summary>
public record Oversell(string CoinId, decimal Quantity);

public record LedgerResult(IReadOnlyList<Position> Positions, Oversell? Error);

public static class Ledger
{
    /// <summary>Average-cost positions. Trades are applied by ExecutedAt, then Id; the first oversell aborts.</summary>
    public static LedgerResult Compute(IEnumerable<PortfolioTrade> trades)
    {
        var state = new Dictionary<string, (decimal Qty, decimal Cost, decimal Realized)>();
        foreach (var t in trades.OrderBy(t => t.ExecutedAt).ThenBy(t => t.Id))
        {
            var (qty, cost, realized) = state.GetValueOrDefault(t.CoinId);
            if (t.Side == "buy")
            {
                qty += t.Quantity;
                cost += t.Quantity * t.PriceUsd;
            }
            else
            {
                if (t.Quantity > qty) return new([], new Oversell(t.CoinId, t.Quantity));
                var avg = cost / qty;
                realized += t.Quantity * (t.PriceUsd - avg);
                qty -= t.Quantity;
                cost = qty == 0 ? 0 : cost - t.Quantity * avg;
            }
            state[t.CoinId] = (qty, cost, realized);
        }
        return new([.. state.Select(kv => new Position(kv.Key, kv.Value.Qty,
            kv.Value.Qty == 0 ? 0 : kv.Value.Cost / kv.Value.Qty, kv.Value.Cost, kv.Value.Realized))], null);
    }
}
