using System.Collections.Concurrent;
using Crypto.MarketData;
using Microsoft.Extensions.Options;

namespace Crypto.Api;

public record CandleDto(long Time, double Open, double High, double Low, double Close, double Volume);

public record HistoryResponse(string Id, string Symbol, string Range, string Interval, CandleDto[] Candles);

public record RangeSpec(string Interval, TimeSpan Step, int Count);

/// <summary>Historial de velas por moneda: sincroniza con Binance (incremental, a lo mucho cada SyncMinutes) y sirve desde SQLite.</summary>
public class HistoryService(BinanceKlinesClient client, HistoricalStore store, IOptions<CoinGeckoOptions> options,
    IConfiguration config, ILogger<HistoryService> log)
{
    public static readonly IReadOnlyDictionary<string, RangeSpec> Ranges = new Dictionary<string, RangeSpec>
    {
        ["7d"] = new("1h", TimeSpan.FromHours(1), 168),
        ["30d"] = new("4h", TimeSpan.FromHours(4), 180),
        ["1y"] = new("1d", TimeSpan.FromDays(1), 365),
    };

    private readonly TimeSpan _syncEvery = TimeSpan.FromMinutes(config.GetValue("MarketData:SyncMinutes", 5));
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastSync = new();

    public bool TryGetCoin(string id, out CoinConfig coin)
    {
        coin = options.Value.Coins.FirstOrDefault(c => c.Id == id)!;
        return coin is not null;
    }

    /// <summary>Null = sin datos y Binance no responde (503).</summary>
    public async Task<HistoryResponse?> GetAsync(CoinConfig coin, string range, RangeSpec spec, CancellationToken ct)
    {
        var step = (long)spec.Step.TotalSeconds;
        var now = DateTimeOffset.UtcNow;
        var from = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds() / step * step - step * spec.Count);

        var key = $"{coin.BinanceSymbol}|{spec.Interval}";
        var gate = _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (!_lastSync.TryGetValue(key, out var last) || now - last >= _syncEvery)
            {
                try
                {
                    await store.SyncAsync(client, coin.BinanceSymbol, spec.Interval, from, ct);
                    _lastSync[key] = now;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    log.LogWarning("No se pudo sincronizar {Key} con Binance: {Message}. Se responde con lo guardado", key, ex.Message);
                }
            }
        }
        finally { gate.Release(); }

        var candles = store.Load(coin.BinanceSymbol, spec.Interval, from).TakeLast(spec.Count)
            .Select(c => new CandleDto(c.Time.ToUnixTimeSeconds(), c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray();
        return candles.Length == 0 ? null : new HistoryResponse(coin.Id, coin.Symbol, range, spec.Interval, candles);
    }
}
