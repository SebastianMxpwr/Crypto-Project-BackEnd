using Crypto.Core;

namespace Crypto.Core.Tests;

public class C3Tests
{
    static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    static PortfolioTrade Tr(long id, string side, decimal q, decimal p, int day) => new(id, "bitcoin", side, q, p, T0.AddDays(day));

    [Fact]
    public void Average_cost_with_two_buys_and_a_partial_sell()
    {
        // 2@100 + 2@200 -> qty 4, cost 600, avg 150. Sell 1@250 -> realized 100, cost 450, qty 3.
        var r = Ledger.Compute([Tr(1, "buy", 2, 100, 0), Tr(2, "buy", 2, 200, 1), Tr(3, "sell", 1, 250, 2)]);

        var p = Assert.Single(r.Positions);
        Assert.Null(r.Error);
        Assert.Equal((3m, 150m, 450m, 100m), (p.Quantity, p.AvgCostUsd, p.CostBasisUsd, p.RealizedPnlUsd));
    }

    [Fact]
    public void Full_sell_leaves_zero_quantity_with_realized()
    {
        var r = Ledger.Compute([Tr(1, "buy", 1, 100, 0), Tr(2, "buy", 2, 200, 1), Tr(3, "sell", 3, 200, 2)]);

        // avg 166.666..; realized = 3 * (200 - avg) = 100
        var p = Assert.Single(r.Positions);
        Assert.Equal((0m, 0m, 0m), (p.Quantity, p.AvgCostUsd, p.CostBasisUsd));
        Assert.Equal(100m, Math.Round(p.RealizedPnlUsd, 10));
    }

    [Fact]
    public void Oversell_returns_error_with_coin_and_quantity()
    {
        var r = Ledger.Compute([Tr(1, "buy", 1, 100, 0), Tr(2, "sell", 1.5m, 100, 1)]);

        Assert.Equal(new Oversell("bitcoin", 1.5m), r.Error);
    }

    [Fact]
    public void ExecutedAt_order_wins_over_insertion_order()
    {
        // The sell is inserted first (id 1) but happened after the buy, so it is valid.
        var ok = Ledger.Compute([Tr(1, "sell", 1, 150, 5), Tr(2, "buy", 1, 100, 0)]);
        // Reversed in time, the sell comes first and oversells.
        var bad = Ledger.Compute([Tr(1, "sell", 1, 150, 0), Tr(2, "buy", 1, 100, 5)]);

        Assert.Null(ok.Error);
        Assert.Equal(50m, ok.Positions[0].RealizedPnlUsd);
        Assert.NotNull(bad.Error);
    }
}
