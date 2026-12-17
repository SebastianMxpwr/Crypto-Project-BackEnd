using Crypto.Core;
using Crypto.MarketData;

namespace Crypto.Api;

public record TradeRequest(string? CoinId, string? Side, decimal? Quantity, decimal? PriceUsd, DateTimeOffset? ExecutedAt);

public static class PortfolioEndpoints
{
    private static readonly TimeSpan FutureTolerance = TimeSpan.FromMinutes(1);
    // Validate-then-write must be atomic, or two concurrent sells could both pass the ledger check.
    private static readonly Lock WriteLock = new();

    public static void MapPortfolioEndpoints(this WebApplication app)
    {
        app.MapGet("/api/portfolio/trades", (PortfolioStore store) => store.List());

        app.MapPost("/api/portfolio/trades", (TradeRequest q, PortfolioStore store, HistoryService coins, PriceStore prices) =>
        {
            if (q.CoinId is null || !coins.TryGetCoin(q.CoinId, out var coin)) return Bad("Moneda no válida");
            if (q.Side is not ("buy" or "sell")) return Bad("La operación debe ser buy o sell");
            if (q.Quantity is not > 0) return Bad("La cantidad debe ser mayor a 0");
            if (q.PriceUsd is <= 0) return Bad("El precio debe ser mayor a 0");
            if (q.PriceUsd is null && q.ExecutedAt is not null) return Bad("Con una fecha indicada, el precio es obligatorio");
            var now = DateTimeOffset.UtcNow;
            if (q.ExecutedAt > now + FutureTolerance) return Bad("La fecha no puede estar en el futuro");

            var price = q.PriceUsd;
            if (price is null)
            {
                price = prices.Latest.FirstOrDefault(p => p.Id == coin.Id)?.PriceUsd;
                if (price is null) return Results.Json(new { error = "Aún no hay precio actual, indícalo a mano" }, statusCode: 503);
            }

            var trade = new PortfolioTrade(long.MaxValue, coin.Id, q.Side, q.Quantity.Value, price.Value, q.ExecutedAt ?? now);
            lock (WriteLock)
            {
                if (Ledger.Compute([.. store.List(), trade]).Error is { } e) return Oversold(coins, e);
                var saved = store.Add(trade);
                return Results.Created($"/api/portfolio/trades/{saved.Id}", saved);
            }
        });

        app.MapDelete("/api/portfolio/trades/{id:long}", (long id, PortfolioStore store, HistoryService coins) =>
        {
            lock (WriteLock)
            {
                var all = store.List();
                if (!all.Any(t => t.Id == id)) return Results.NotFound(new { error = "Operación no encontrada" });
                if (Ledger.Compute(all.Where(t => t.Id != id)).Error is { } e) return Oversold(coins, e);
                store.Delete(id);
                return Results.NoContent();
            }
        });

        app.MapGet("/api/portfolio", (PortfolioStore store, HistoryService coins, PriceStore prices) =>
        {
            var positions = Ledger.Compute(store.List()).Positions
                .Where(p => p.Quantity != 0 || p.RealizedPnlUsd != 0)
                .Select(p =>
                {
                    coins.TryGetCoin(p.CoinId, out var coin);
                    var price = prices.Latest.FirstOrDefault(s => s.Id == p.CoinId)?.PriceUsd;
                    var value = price * p.Quantity;
                    var unrealized = value - p.CostBasisUsd;
                    return new PortfolioPositionDto(p.CoinId, coin?.Symbol ?? p.CoinId, coin?.Name ?? p.CoinId, p.Quantity, p.AvgCostUsd,
                        p.CostBasisUsd, p.RealizedPnlUsd, price, value, unrealized,
                        p.CostBasisUsd == 0 ? null : unrealized / p.CostBasisUsd * 100);
                })
                .OrderByDescending(p => p.ValueUsd ?? 0).ThenBy(p => p.CoinId).ToList();

            var open = positions.Where(p => p.Quantity != 0).ToList();
            var priced = open.All(p => p.PriceUsd is not null);
            decimal? value = priced ? open.Sum(p => p.ValueUsd!.Value) : null;
            var cost = positions.Sum(p => p.CostBasisUsd);
            var realized = positions.Sum(p => p.RealizedPnlUsd);
            decimal? unreal = value - cost;
            return new PortfolioDto(positions, new TotalsDto(cost, realized, value, unreal, unreal + realized));
        });
    }

    private static IResult Bad(string msg) => Results.BadRequest(new { error = msg });

    private static IResult Oversold(HistoryService coins, Oversell e)
    {
        var symbol = coins.TryGetCoin(e.CoinId, out var c) ? c.Symbol : e.CoinId;
        return Results.Conflict(new { error = $"No tienes suficiente {symbol} para vender {e.Quantity}" });
    }
}

public record PortfolioPositionDto(string CoinId, string Symbol, string Name, decimal Quantity, decimal AvgCostUsd, decimal CostBasisUsd,
    decimal RealizedPnlUsd, decimal? PriceUsd, decimal? ValueUsd, decimal? UnrealizedPnlUsd, decimal? UnrealizedPct);

public record TotalsDto(decimal CostBasisUsd, decimal RealizedPnlUsd, decimal? ValueUsd, decimal? UnrealizedPnlUsd, decimal? TotalPnlUsd);

public record PortfolioDto(IReadOnlyList<PortfolioPositionDto> Positions, TotalsDto Totals);
