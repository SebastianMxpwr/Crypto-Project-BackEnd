namespace Crypto.Api;

public record PriceSnapshot(string Id, string Symbol, string Name, decimal PriceUsd, double? Change24hPct, DateTime UpdatedAt);
