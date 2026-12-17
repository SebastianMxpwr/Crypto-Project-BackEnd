using System.Net.Http.Json;

namespace Crypto.Api;

public record FxRate(string Base, string Quote, decimal Rate, string Date);

/// <summary>USD/MXN from Frankfurter (ECB, no key). One value per business day, cached 1 h.</summary>
public class FxClient(HttpClient http, TimeProvider clock)
{
    private static readonly TimeSpan Ttl = TimeSpan.FromHours(1);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private FxRate? _cached;
    private DateTimeOffset _fetchedAt;

    /// <summary>Null only when the source fails and nothing was cached yet.</summary>
    public async Task<FxRate?> GetUsdMxnAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_cached is not null && clock.GetUtcNow() - _fetchedAt < Ttl) return _cached;
            try
            {
                var d = await http.GetFromJsonAsync<Dto>("latest?base=USD&symbols=MXN", ct);
                if (d?.Rates is { } r && r.TryGetValue("MXN", out var mxn) && mxn > 0 && d.Date is not null)
                {
                    _cached = new FxRate("USD", "MXN", mxn, d.Date);
                    _fetchedAt = clock.GetUtcNow();
                }
            }
            catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                // fall through to whatever is cached
            }
            return _cached;
        }
        finally { _gate.Release(); }
    }

    private record Dto(string? Date, Dictionary<string, decimal>? Rates);
}

public static class FxEndpoints
{
    public static void MapFxEndpoints(this WebApplication app) =>
        app.MapGet("/api/fx/usd-mxn", async (FxClient fx, CancellationToken ct) =>
            await fx.GetUsdMxnAsync(ct) is { } r
                ? Results.Ok(r)
                : Results.Json(new { error = "Tipo de cambio no disponible" }, statusCode: 503));
}
