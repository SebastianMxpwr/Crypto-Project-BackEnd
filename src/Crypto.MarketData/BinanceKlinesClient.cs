using System.Globalization;
using System.Text.Json;
using Crypto.Core;

namespace Crypto.MarketData;

/// <summary>Public market data only (data-api.binance.vision mirror). No keys, no orders.</summary>
public sealed class BinanceKlinesClient(HttpClient http, Func<DateTimeOffset>? now = null, TimeSpan? pause = null)
{
    public const string BaseUrl = "https://data-api.binance.vision/api/v3/";
    private const int PageSize = 1000;
    private readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.UtcNow);
    private readonly TimeSpan _pause = pause ?? TimeSpan.FromMilliseconds(250); // well under 5 req/s

    /// <summary>Closed candles with open time in [start, end], paged by startTime. The still-open candle is dropped.</summary>
    public async Task<List<Candle>> GetKlinesAsync(string symbol, string interval, DateTimeOffset start,
        DateTimeOffset? end = null, CancellationToken ct = default)
    {
        var all = new List<Candle>();
        long next = start.ToUnixTimeMilliseconds();
        long nowMs = _now().ToUnixTimeMilliseconds();
        while (true)
        {
            var url = $"klines?symbol={Uri.EscapeDataString(symbol)}&interval={Uri.EscapeDataString(interval)}&startTime={next}&limit={PageSize}"
                + (end is null ? "" : $"&endTime={end.Value.ToUnixTimeMilliseconds()}");
            using var resp = await http.GetAsync(new Uri(new Uri(BaseUrl), url), ct);
            resp.EnsureSuccessStatusCode();
            var (page, hitOpen) = Parse(await resp.Content.ReadAsStringAsync(ct), nowMs);
            all.AddRange(page);
            if (hitOpen || page.Count == 0 || page.Count < PageSize) break;
            next = page[^1].Time.ToUnixTimeMilliseconds() + 1;
            await Task.Delay(_pause, ct);
        }
        return all;
    }

    /// <summary>Parses the klines array. Candles whose close time is not yet in the past are dropped (hitOpen = true).</summary>
    public static (List<Candle> Candles, bool HitOpen) Parse(string json, long nowMs)
    {
        var list = new List<Candle>();
        bool hitOpen = false;
        using var doc = JsonDocument.Parse(json);
        foreach (var k in doc.RootElement.EnumerateArray())
        {
            if (k[6].GetInt64() >= nowMs) { hitOpen = true; continue; }
            double D(int i) => double.Parse(k[i].GetString()!, CultureInfo.InvariantCulture);
            list.Add(new Candle(DateTimeOffset.FromUnixTimeMilliseconds(k[0].GetInt64()), D(1), D(2), D(3), D(4), D(5)));
        }
        return (list, hitOpen);
    }
}
