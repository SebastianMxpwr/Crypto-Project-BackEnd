namespace Crypto.Core;

// Everything is double: this is a simulation, not accounting. Long-only (spot). Times in UTC.
public record Candle(DateTimeOffset Time, double Open, double High, double Low, double Close, double Volume);

public interface IMarketFeed
{
    IAsyncEnumerable<Candle> StreamAsync(CancellationToken ct);
}
