using System.Runtime.CompilerServices;
using Crypto.Core;

namespace Crypto.MarketData;

/// <summary>Live source for the bot. The first <see cref="WarmupCount"/> candles it emits are warm-up (history only, no trading).</summary>
public interface ILiveFeed : IMarketFeed
{
    int WarmupCount { get; }
    /// <summary>Called with a message when the source fails, and with null when it recovers.</summary>
    Action<string?>? OnError { get; set; }
}

/// <summary>Demo: the synthetic walk, 200 warm-up candles at once and then one candle every `delay`.</summary>
public sealed class DemoLiveFeed(int seed, TimeSpan interval, TimeSpan delay, DateTimeOffset? start = null) : ILiveFeed
{
    public int WarmupCount => 200;
    public Action<string?>? OnError { get; set; }

    public async IAsyncEnumerable<Candle> StreamAsync([EnumeratorCancellation] CancellationToken ct)
    {
        var first = start ?? DateTimeOffset.UtcNow - interval * WarmupCount;
        int n = 0;
        await foreach (var c in new SyntheticFeed(seed, interval: interval, start: first).StreamAsync(ct))
        {
            yield return c;
            if (++n >= WarmupCount) await Task.Delay(delay, ct);
        }
    }
}

/// <summary>Online (read-only): preloads the last 300 closed candles, then emits only new closed ones.</summary>
public sealed class BinanceLiveFeed(BinanceKlinesClient client, string symbol, string interval, TimeSpan span, TimeSpan poll) : ILiveFeed
{
    public int WarmupCount => 300;
    public Action<string?>? OnError { get; set; }

    // shortcut: REST polling en vez de websocket; pasar a websocket si se usan intervalos < 1m
    public async IAsyncEnumerable<Candle> StreamAsync([EnumeratorCancellation] CancellationToken ct)
    {
        DateTimeOffset? last = null;
        while (true)
        {
            var from = last?.AddMilliseconds(1) ?? DateTimeOffset.UtcNow - span * (WarmupCount + 20);
            var batch = await TryPoll(from, ct);
            if (batch is not null)
            {
                if (last is null) batch = batch.TakeLast(WarmupCount).ToList();
                foreach (var c in batch) { last = c.Time; yield return c; }
            }
            await Task.Delay(poll, ct);
        }
    }

    // A failed poll is reported and retried on the next cycle; it never ends the stream.
    private async Task<List<Candle>?> TryPoll(DateTimeOffset from, CancellationToken ct)
    {
        try
        {
            var r = await client.GetKlinesAsync(symbol, interval, from, null, ct);
            OnError?.Invoke(null);
            return r;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            OnError?.Invoke($"No se pudo consultar Binance: {ex.Message}");
            return null;
        }
    }
}
