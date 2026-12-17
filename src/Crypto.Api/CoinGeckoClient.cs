using System.Net.Http.Json;
using Microsoft.Extensions.Options;

namespace Crypto.Api;

public class CoinGeckoClient(HttpClient http, IOptions<CoinGeckoOptions> options)
{
    private readonly CoinGeckoOptions _opt = options.Value;

    /// <summary>Throws HttpRequestException (with StatusCode) on non-2xx, JsonException on bad JSON.</summary>
    public async Task<PriceSnapshot[]> GetPricesAsync(CancellationToken ct = default)
    {
        var ids = string.Join(',', _opt.Coins.Select(c => c.Id));
        using var req = new HttpRequestMessage(HttpMethod.Get,
            $"simple/price?ids={ids}&vs_currencies=usd&include_24hr_change=true&include_last_updated_at=true");
        if (!string.IsNullOrWhiteSpace(_opt.ApiKey))
            req.Headers.Add("x-cg-demo-api-key", _opt.ApiKey);

        using var res = await http.SendAsync(req, ct);
        res.EnsureSuccessStatusCode();
        var data = await res.Content.ReadFromJsonAsync<Dictionary<string, Dictionary<string, double>>>(ct)
                   ?? throw new System.Text.Json.JsonException("Respuesta vacia de CoinGecko");

        var list = new List<PriceSnapshot>();
        foreach (var c in _opt.Coins)
        {
            if (!data.TryGetValue(c.Id, out var d) || !d.TryGetValue("usd", out var usd)) continue;
            double? change = d.TryGetValue("usd_24h_change", out var ch) ? ch : null;
            var updated = d.TryGetValue("last_updated_at", out var ts)
                ? DateTimeOffset.FromUnixTimeSeconds((long)ts).UtcDateTime
                : DateTime.UtcNow;
            list.Add(new PriceSnapshot(c.Id, c.Symbol, c.Name, (decimal)usd, change, updated));
        }
        return [.. list];
    }
}
