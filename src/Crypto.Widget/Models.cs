using System.Text.Json;

namespace Crypto.Widget;

public record PriceSnapshot(string Id, string Symbol, string Name, decimal PriceUsd, double? Change24hPct);
public record FxRate(decimal Rate, string Date);
public record BotMetrics(double TotalReturnPct, int Trades);
public record BotStatus(string State, string? Symbol, string? Interval, string? StrategyName, double InitialCash, double Equity, BotMetrics? Metrics);

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}
